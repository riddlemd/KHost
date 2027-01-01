using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Media;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Services;

internal class DatabaseInitializer : IDatabaseInitializer
{
    private readonly IDbContextFactory<DefaultContext> _contextFactory;
    private readonly ILogger<DatabaseInitializer> _logger;
    private readonly IVisualisationPlaylistService _visualizationPlaylistService;
    private readonly IVisualiserPresetService _visualizerPresetService;

    public DatabaseInitializer(
        IDbContextFactory<DefaultContext> contextFactory,
        ILogger<DatabaseInitializer> logger,
        IVisualisationPlaylistService visualizationPlaylistService,
        IVisualiserPresetService visualizerPresetService)
    {
        _contextFactory = contextFactory;
        _logger = logger;
        _visualizationPlaylistService = visualizationPlaylistService;
        _visualizerPresetService = visualizerPresetService;
    }

    public async Task InitializeAsync()
    {
        var databaseDirectory = DatabaseLocation.DirectoryPath;

        _logger.LogInformation("Ensuring database directory exists at {Path}", databaseDirectory);
        if (!Directory.Exists(databaseDirectory))
            Directory.CreateDirectory(databaseDirectory!);

        _logger.LogInformation("Creating database context");
        using var context = await _contextFactory.CreateDbContextAsync();

        _logger.LogInformation("Running EF Core migrations");
        await context.Database.MigrateAsync();

        await FoldUnfoldedMediaTitlesAsync();
        await FoldUnfoldedMediaPathsAsync();
        await SweepStalledDownloadsAsync();
        await ReconcileFileLifetimeAsync();
        await EnsureShippedVisualizationPlaylistsAsync();

        _logger.LogInformation("Database initialization complete");
    }

    // MIGRATION: media rows with empty TitleFolded/ArtistFolded (written before 2.0.0) -> folded sort columns;
    //   remove when no supported update path starts before 2.0.0
    /// <summary>Fills the title and artist sort columns on rows written before they existed.</summary>
    /// <remarks>The fold is Unidecode, which SQL cannot run, so the migration leaves them empty.</remarks>
    internal async Task FoldUnfoldedMediaTitlesAsync()
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        var candidates = await context.Media
            .Where(m => (EF.Property<string>(m, EntityFolding.TitleFolded) == "" && m.Title != "")
                     || (EF.Property<string>(m, EntityFolding.ArtistFolded) == "" && m.Artist != ""))
            .Select(m => new
            {
                Media = m,
                Title = EF.Property<string>(m, EntityFolding.TitleFolded),
                Artist = EF.Property<string>(m, EntityFolding.ArtistFolded),
            })
            .ToListAsync();

        // A title that legitimately folds to nothing would otherwise be rewritten on every start.
        var stale = candidates
            .Where(c => c.Title != EntityFolding.FoldMedia(c.Media.Title) || c.Artist != EntityFolding.FoldMedia(c.Media.Artist))
            .Select(c => c.Media)
            .ToList();

        if (stale.Count == 0) return;

        // Attaching is enough: the context folds every changed entity as it saves.
        foreach (var media in stale)
            context.Update(media);

        await context.SaveChangesAsync();
        _logger.LogInformation("Folded the sort title and artist of {Count} media row(s)", stale.Count);
    }

    // MIGRATION: media rows with empty FilePathFolded (written before 2.6.0) -> folded path column;
    //   remove when no supported update path starts before 2.6.0
    /// <summary>Fills the folded path of rows written before the column existed; returns how many.</summary>
    /// <remarks>Done here, not in the migration: SQLite's upper() folds ASCII only, so it would store
    /// "SöNG" for "Söng" where .NET folds to "SÖNG", and that row would never be found by its path.
    /// A filled row is never empty again, so later starts find nothing to do.</remarks>
    internal async Task<int> FoldUnfoldedMediaPathsAsync()
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        var unfolded = await context.Media
            .Where(m => EF.Property<string>(m, EntityFolding.FilePathFolded) == "" && m.FilePath != "")
            .Select(m => new { m.Id, m.FilePath })
            .ToListAsync();

        if (unfolded.Count == 0) return 0;

        // Only the folded column is written, so nothing else on the row is touched; one transaction,
        // so a large library is one commit rather than one per row.
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            foreach (var row in unfolded)
            {
                var folded = EntityFolding.FoldPath(row.FilePath);
                await context.Media
                    .Where(m => m.Id == row.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => EF.Property<string>(m, EntityFolding.FilePathFolded), folded));
            }

            await transaction.CommitAsync();
        }

        _logger.LogInformation("Filled the folded file path of {Count} media row(s)", unfolded.Count);
        return unfolded.Count;
    }

    internal async Task SweepStalledDownloadsAsync()
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        // MediaStatuses.Acquiring rather than IsAcquiring(): this has to reach SQL as an IN clause,
        // and a row left mid-render is as stalled as one left mid-download.
        var stalled = await context.Media.Where(m => MediaStatuses.Acquiring.Contains(m.Status)).ToListAsync();
        if (stalled.Count == 0)
            return;

        // NoTracking context: mutating the property alone leaves nothing for SaveChanges to see,
        // so each row has to be attached and marked Modified explicitly.
        foreach (var media in stalled)
        {
            // A row its provider asked the host to keep waits to be fetched again rather than for a host to mend it.
            media.Status = media.HasFileLifetime() && !File.Exists(media.FilePath) ? MediaStatus.NotDownloaded : MediaStatus.Broken;
            context.Update(media);
        }

        await context.SaveChangesAsync();

        _logger.LogWarning("Swept {Count} stalled download(s) left mid-download by an unclean shutdown to Broken", stalled.Count);
    }

    /// <summary>Squares a marked row's status with its file: a file gone while KHost was not looking
    /// (a kill before the close pass, a hand delete) waits to be fetched again, and one put back is playable.</summary>
    internal async Task ReconcileFileLifetimeAsync()
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        var marked = await context.Media.Where(m => m.IsEphemeral || m.IsSingleUse).ToListAsync();
        var moved = 0;

        foreach (var media in marked)
        {
            var next = media.Status switch
            {
                MediaStatus.Ready when !File.Exists(media.FilePath) => MediaStatus.NotDownloaded,
                MediaStatus.NotDownloaded when File.Exists(media.FilePath) => MediaStatus.Ready,
                var same => same,
            };

            if (next == media.Status) continue;

            media.Status = next;
            context.Update(media);
            moved++;
        }

        if (moved == 0) return;

        await context.SaveChangesAsync();
        _logger.LogInformation("Squared {Count} ephemeral or single-use row(s) with their files at startup", moved);
    }

    /// <summary>Puts either shipped playlist back if it is somehow gone. The migrations seed new
    /// and upgraded databases once; this covers a row deleted out from under the app some other way,
    /// since the service itself refuses to delete them.</summary>
    internal async Task EnsureShippedVisualizationPlaylistsAsync()
    {
        // Reads the live ambient set rather than a copy, so an ambient scene added later is
        // covered by a restore without this method needing to change.
        var ambient = _visualizerPresetService.ReadAll()
            .Where(p => p.Source == VisualiserPresetSource.BuiltIn && p.Name.StartsWith("ambient-", StringComparison.Ordinal))
            .Select(p => p.Name)
            .ToList();

        await EnsurePlaylistAsync(ShippedVisualizationPlaylists.BasicId, ShippedVisualizationPlaylists.BasicName,
            ambient.Where(name => !ShippedVisualizationPlaylists.AdvancedScenes.Contains(name)));
        await EnsurePlaylistAsync(ShippedVisualizationPlaylists.AdvancedId, ShippedVisualizationPlaylists.AdvancedName,
            ambient.Where(ShippedVisualizationPlaylists.AdvancedScenes.Contains));
    }

    private async Task EnsurePlaylistAsync(Guid id, string name, IEnumerable<string> scenes)
    {
        if (await _visualizationPlaylistService.ReadWithEntriesAsync(id) is not null)
            return;

        _logger.LogWarning("The shipped visualization playlist {Name} was missing; recreating it", name);

        var entries = scenes.Select(scene => new VisualisationEntry { PresetSource = VisualiserPresetSource.BuiltIn, PresetName = scene }).ToList();
        await _visualizationPlaylistService.CreateAsync(new VisualisationPlaylist { Id = id, Name = name });
        await _visualizationPlaylistService.ReplaceEntriesAsync(id, entries);
    }
}
