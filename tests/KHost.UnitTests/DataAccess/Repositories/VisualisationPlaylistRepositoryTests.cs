using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using KHost.DataAccess.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.DataAccess.Repositories;

/// <summary>Against a database built by the migrations, not EnsureCreated, so a model change with no
/// migration behind it fails here.</summary>
// Unpooled so each file can be deleted once its context closes. Never SqliteConnection.ClearAllPools():
// it disposes every pooled handle in the process, including ones other tests are using right now.
public class VisualisationPlaylistRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"khost-visualisations-{Guid.NewGuid():N}.db");
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly VisualisationPlaylistRepository _repository;
    private readonly List<string> _extraPaths = [];

    public VisualisationPlaylistRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite($"Data Source={_dbPath};Pooling=False")
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        _factory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<DefaultContext>>();

        using var context = _factory.CreateDbContext();
        context.Database.Migrate();

        _repository = new VisualisationPlaylistRepository(_factory, NullLogger<BaseRepository<VisualisationPlaylist>>.Instance);
    }

    /// <summary>A database of its own, migrated to just before the advanced playlist, deleted with the test's.</summary>
    private async Task<DefaultContext> MigratedToBeforeAdvancedAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"khost-visualisations-advanced-{Guid.NewGuid():N}.db");
        _extraPaths.Add(path);
        var context = new DefaultContext(new DbContextOptionsBuilder<DefaultContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
        await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261009024846_AddPerformanceBackground");
        Assert.Equal("Default Visualizations", (await context.VisualisationPlaylists.AsNoTracking().SingleAsync()).Name);
        return context;
    }

    public void Dispose()
    {
        foreach (var path in _extraPaths) try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TheMigrations_LeaveNothingOfTheModelUnmigrated()
    {
        using var context = _factory.CreateDbContext();

        Assert.False(context.Database.HasPendingModelChanges());
    }

    /// <summary>A fresh install: migrating from nothing seeds the built-in playlist, which is what
    /// every install (including this test's own database) goes through.</summary>
    [Fact]
    public async Task Migrate_AFreshDatabase_SeedsTheDefaultPlaylistWithTheAmbientScenesInOrder()
    {
        var playlist = await _repository.ReadWithEntriesAsync(VisualisationPlaylist.DefaultId);

        Assert.NotNull(playlist);
        Assert.Equal(("Basic Backgrounds", false), (playlist!.Name, playlist.Shuffle));
        Assert.Equal(
            ["ambient-gradient", "ambient-bokeh", "ambient-embers", "ambient-rings", "ambient-beams"],
            playlist.Entries.Select(e => e.PresetName));
        Assert.Equal([0, 1, 2, 3, 4], playlist.Entries.Select(e => e.Position));
        Assert.All(playlist.Entries, e => Assert.Equal(VisualiserPresetSource.BuiltIn, e.PresetSource));
    }

    [Fact]
    public async Task Migrate_AFreshDatabase_SeedsTheAdvancedPlaylistWithTheShaderScenesInOrder()
    {
        var playlist = await _repository.ReadWithEntriesAsync(ShippedVisualisationPlaylists.AdvancedId);

        Assert.NotNull(playlist);
        Assert.Equal(("Advanced Backgrounds", "advanced backgrounds", false), (playlist!.Name, playlist.NameFolded, playlist.Shuffle));
        Assert.Equal(ShippedVisualisationPlaylists.AdvancedScenes, playlist.Entries.Select(e => e.PresetName));
        Assert.Equal(Enumerable.Range(0, 9), playlist.Entries.Select(e => e.Position));
        Assert.All(playlist.Entries, e => Assert.Equal(
            (VisualiserPresetSource.BuiltIn, 100, 100, 100, 32, "#33ccff", VisualiserColorScheme.Classic),
            (e.PresetSource, e.Brightness, e.Saturation, e.Sensitivity, e.BarCount, e.Color, e.ColorScheme)));
    }

    /// <summary>An install from before the advanced playlist: the shipped name moves to Basic
    /// Backgrounds, and Advanced Backgrounds arrives beside it.</summary>
    [Fact]
    public async Task Migrate_ADatabaseFromBeforeTheAdvancedPlaylist_RenamesTheDefaultAndAddsAdvanced()
    {
        await using var context = await MigratedToBeforeAdvancedAsync();

        await context.Database.MigrateAsync();

        var basic = await context.VisualisationPlaylists.SingleAsync(p => p.Id == ShippedVisualisationPlaylists.BasicId);
        Assert.Equal(("Basic Backgrounds", "basic backgrounds"), (basic.Name, basic.NameFolded));
        Assert.Equal(9, await context.Set<VisualisationEntry>().CountAsync(e => e.VisualisationPlaylistId == ShippedVisualisationPlaylists.AdvancedId));
    }

    [Fact]
    public async Task Migrate_ADatabaseWhoseHostRenamedTheDefault_KeepsTheirName()
    {
        await using var context = await MigratedToBeforeAdvancedAsync();
        await context.Database.ExecuteSqlRawAsync(
            """UPDATE "VisualisationPlaylists" SET "Name" = 'Our Room', "NameFolded" = 'our room' WHERE "Id" = '00000000-0000-0000-0000-000000000001'""");

        await context.Database.MigrateAsync();

        var basic = await context.VisualisationPlaylists.SingleAsync(p => p.Id == ShippedVisualisationPlaylists.BasicId);
        Assert.Equal("Our Room", basic.Name);
    }

    /// <summary>A database that predates this migration gets the row on its next upgrade, same as a
    /// fresh install — the case an existing, already-in-use host hits.</summary>
    [Fact]
    public async Task Migrate_ADatabaseFromBeforeTheDefaultPlaylist_GetsItOnUpgrade()
    {
        var path = Path.Combine(Path.GetTempPath(), $"khost-visualisations-preexisting-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<DefaultContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        try
        {
            await using var context = new DefaultContext(options);
            await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20260928172930_AddBuiltInVisualisations");

            Assert.Empty(context.VisualisationPlaylists);

            await context.Database.MigrateAsync();

            var playlist = await context.VisualisationPlaylists
                .Include(p => p.Entries.OrderBy(e => e.Position))
                .SingleAsync(p => p.Id == VisualisationPlaylist.DefaultId);
            Assert.Equal(
                ["ambient-gradient", "ambient-bokeh", "ambient-embers", "ambient-rings", "ambient-beams"],
                playlist.Entries.Select(e => e.PresetName));
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task CreateAsync_FoldsTheName()
    {
        var created = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Björk Night", Shuffle = true });

        var stored = await _repository.ReadAsync(created.Id);

        Assert.Equal("bjork night", stored!.NameFolded);
        Assert.True(stored.Shuffle);
    }

    [Fact]
    public async Task ReplaceEntriesAsync_KeepsTheOrderGivenAndEverySetting()
    {
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        var keptId = Guid.NewGuid();

        await _repository.ReplaceEntriesAsync(playlist.Id,
        [
            new() { Id = keptId, PresetName = "Second", PresetSource = VisualiserPresetSource.Imported, Brightness = 80, Saturation = 150, Sensitivity = 250, Position = 9 },
            new() { Id = Guid.Empty, PresetName = "First" },
        ]);

        var loaded = await _repository.ReadWithEntriesAsync(playlist.Id);

        Assert.Equal(["Second", "First"], loaded!.Entries.Select(e => e.PresetName));
        Assert.Equal([0, 1], loaded.Entries.Select(e => e.Position));
        var first = loaded.Entries[0];
        Assert.Equal((keptId, VisualiserPresetSource.Imported, 80, 150, 250),
            (first.Id, first.PresetSource, first.Brightness, first.Saturation, first.Sensitivity));
        Assert.NotEqual(Guid.Empty, loaded.Entries[1].Id);
    }

    [Fact]
    public async Task ReplaceEntriesAsync_KeepsABuiltInsOptions()
    {
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });

        await _repository.ReplaceEntriesAsync(playlist.Id,
        [
            new() { PresetName = "mirrored-bars", PresetSource = VisualiserPresetSource.BuiltIn, BarCount = 64, ColorScheme = VisualiserColorScheme.Single, Color = "#ff8800" },
        ]);

        var entry = Assert.Single((await _repository.ReadWithEntriesAsync(playlist.Id))!.Entries);
        Assert.Equal((VisualiserPresetSource.BuiltIn, "mirrored-bars", 64, VisualiserColorScheme.Single, "#ff8800"),
            (entry.PresetSource, entry.PresetName, entry.BarCount, entry.ColorScheme, entry.Color));
    }

    /// <summary>The entry is copied field by field, so a new field is easily left behind.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplaceEntriesAsync_KeepsWhetherItRespectsTheVenueTheme(bool respects)
    {
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });

        await _repository.ReplaceEntriesAsync(playlist.Id, [new() { PresetName = "ambient-nebula", RespectsVenueTheme = respects }]);

        Assert.Equal(respects, Assert.Single((await _repository.ReadWithEntriesAsync(playlist.Id))!.Entries).RespectsVenueTheme);
    }

    [Fact]
    public async Task Migrate_AFreshDatabase_ShipsBothPlaylistsRespectingTheVenueTheme()
    {
        var entries = (await _repository.ReadWithEntriesAsync(ShippedVisualisationPlaylists.BasicId))!.Entries
            .Concat((await _repository.ReadWithEntriesAsync(ShippedVisualisationPlaylists.AdvancedId))!.Entries)
            .ToList();

        Assert.Equal(14, entries.Count);
        Assert.All(entries, e => Assert.True(e.RespectsVenueTheme, e.PresetName));
    }

    /// <summary>On upgrade a host's own entries keep the colors they were given; the shipped ones,
    /// having none of their own to keep, take the venue's.</summary>
    [Fact]
    public async Task Migrate_ADatabaseFromBeforeVenueThemes_TurnsItOnForTheShippedPlaylistsOnly()
    {
        await using var context = await MigratedToBeforeAdvancedAsync();
        await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261009150303_AddAdvancedBackgroundsPlaylist");
        var ownPlaylist = Guid.NewGuid().ToString().ToUpperInvariant();
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO VisualisationPlaylists (Id, Name, NameFolded, Shuffle) VALUES ({0}, 'Mine', 'mine', 0)", ownPlaylist);
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO VisualisationEntries (Id, VisualisationPlaylistId, Position, PresetSource, PresetName, Brightness, Saturation, Sensitivity, BarCount, Colour, ColourScheme) VALUES ({0}, {1}, 0, 2, 'ambient-bokeh', 100, 100, 100, 32, '#ff8800', 2)",
            Guid.NewGuid().ToString().ToUpperInvariant(), ownPlaylist);

        await context.Database.MigrateAsync();

        var entries = await context.VisualisationEntries.AsNoTracking().ToListAsync();
        Assert.False(entries.Single(e => e.VisualisationPlaylistId == Guid.Parse(ownPlaylist)).RespectsVenueTheme);
        Assert.All(entries.Where(e => e.VisualisationPlaylistId != Guid.Parse(ownPlaylist)), e => Assert.True(e.RespectsVenueTheme, e.PresetName));
        Assert.Equal(14, entries.Count(e => e.VisualisationPlaylistId != Guid.Parse(ownPlaylist)));
    }

    /// <summary>The columns were named Colour and ColourScheme until the code said "color": an entry
    /// saved under them keeps its color and scheme through the rename.</summary>
    [Fact]
    public async Task Migrate_AnEntrySavedUnderTheColourColumns_KeepsItsColorAndScheme()
    {
        await using var context = await MigratedToBeforeAdvancedAsync();
        await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261009150303_AddAdvancedBackgroundsPlaylist");
        var ownPlaylist = Guid.NewGuid().ToString().ToUpperInvariant();
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO VisualisationPlaylists (Id, Name, NameFolded, Shuffle) VALUES ({0}, 'Mine', 'mine', 0)", ownPlaylist);
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO VisualisationEntries (Id, VisualisationPlaylistId, Position, PresetSource, PresetName, Brightness, Saturation, Sensitivity, BarCount, Colour, ColourScheme) VALUES ({0}, {1}, 0, 2, 'ambient-bokeh', 100, 100, 100, 32, '#ff8800', 2)",
            Guid.NewGuid().ToString().ToUpperInvariant(), ownPlaylist);

        await context.Database.MigrateAsync();

        var mine = (await context.VisualisationEntries.AsNoTracking().ToListAsync()).Single(e => e.VisualisationPlaylistId == Guid.Parse(ownPlaylist));
        Assert.Equal(("#ff8800", (VisualiserColorScheme)2), (mine.Color, mine.ColorScheme));
    }

    [Fact]
    public async Task ReplaceEntriesAsync_KeepsAVideosMediaId()
    {
        var video = Guid.NewGuid();
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });

        await _repository.ReplaceEntriesAsync(playlist.Id,
        [
            new() { PresetSource = VisualiserPresetSource.Video, VideoMediaId = video },
            new() { PresetName = "A" },
        ]);

        var entries = (await _repository.ReadWithEntriesAsync(playlist.Id))!.Entries;
        Assert.Equal([(VisualiserPresetSource.Video, (Guid?)video), (VisualiserPresetSource.Bundled, null)],
            entries.Select(e => (e.PresetSource, e.VideoMediaId)));
    }

    /// <summary>An entry saved before the built-in options existed reads as a fresh entry would.</summary>
    [Fact]
    public async Task Migrate_AnEntryFromBeforeTheBuiltIns_TakesTheDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"khost-visualisations-old-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<DefaultContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        try
        {
            await using (var context = new DefaultContext(options))
            {
                await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20260928135813_AddVisualisationPlaylists");
                // As EF writes a Guid here: upper-case text, which a bound Guid (a blob) is not.
                var playlistId = Guid.NewGuid().ToString().ToUpperInvariant();
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO VisualisationPlaylists (Id, Name, NameFolded, Shuffle) VALUES ({0}, 'Old', 'old', 0)", playlistId);
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO VisualisationEntries (Id, VisualisationPlaylistId, Position, PresetSource, PresetName, Brightness, Saturation, Sensitivity, DarkenBehindWords) VALUES ({0}, {1}, 0, 0, '_Mig_049', 100, 100, 100, 1)",
                    Guid.NewGuid().ToString().ToUpperInvariant(), playlistId);

                await context.Database.MigrateAsync();

                // Not .SingleAsync(): the same run also seeds the default playlist's five entries.
                var entry = await context.VisualisationEntries.SingleAsync(e => e.VisualisationPlaylistId == Guid.Parse(playlistId));
                Assert.Equal((VisualisationEntry.DefaultBarCount, VisualiserColorScheme.Classic, VisualisationEntry.DefaultColor),
                    (entry.BarCount, entry.ColorScheme, entry.Color));
            }
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    /// <summary>The dropped column takes nothing with it: a row written while it still existed
    /// survives the migration, PresetName and all.</summary>
    [Fact]
    public async Task Migrate_DropsDarkenBehindWords_AndKeepsTheRowThatHadIt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"khost-visualisations-darken-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<DefaultContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        try
        {
            await using (var context = new DefaultContext(options))
            {
                // The last migration to still carry the column.
                await context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20260928183750_AddDefaultVisualisationPlaylist");
                var playlistId = Guid.NewGuid().ToString().ToUpperInvariant();
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO VisualisationPlaylists (Id, Name, NameFolded, Shuffle) VALUES ({0}, 'Old', 'old', 0)", playlistId);
                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO VisualisationEntries (Id, VisualisationPlaylistId, Position, PresetSource, PresetName, Brightness, Saturation, Sensitivity, DarkenBehindWords) VALUES ({0}, {1}, 0, 0, 'KeptAcrossTheDrop', 100, 100, 100, 1)",
                    Guid.NewGuid().ToString().ToUpperInvariant(), playlistId);

                await context.Database.MigrateAsync();

                var entry = await context.VisualisationEntries.SingleAsync(e => e.VisualisationPlaylistId == Guid.Parse(playlistId));
                Assert.Equal("KeptAcrossTheDrop", entry.PresetName);
            }
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ReplaceEntriesAsync_AReorder_ReplacesTheOldList()
    {
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _repository.ReplaceEntriesAsync(playlist.Id, [new() { PresetName = "A" }, new() { PresetName = "B" }]);
        var first = (await _repository.ReadWithEntriesAsync(playlist.Id))!.Entries;

        await _repository.ReplaceEntriesAsync(playlist.Id, [first[1], first[0]]);

        Assert.Equal(["B", "A"], (await _repository.ReadWithEntriesAsync(playlist.Id))!.Entries.Select(e => e.PresetName));
    }

    [Fact]
    public async Task ReadAllWithEntriesAsync_EveryPlaylistByNameWithItsEntries()
    {
        var zed = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Zed" });
        var alpha = await _repository.CreateAsync(new VisualisationPlaylist { Name = "alpha" });
        await _repository.ReplaceEntriesAsync(zed.Id, [new() { PresetName = "Z1" }, new() { PresetName = "Z2" }]);

        var all = await _repository.ReadAllWithEntriesAsync();

        // Both shipped playlists are migration-seeded, folding between the two.
        Assert.Equal(["Advanced Backgrounds", "alpha", "Basic Backgrounds", "Zed"], all.Select(p => p.Name));
        Assert.Equal(["Z1", "Z2"], all.Single(p => p.Name == "Zed").Entries.Select(e => e.PresetName));
        Assert.Empty(all.Single(p => p.Name == "alpha").Entries);
    }

    // The venue dialog lists playlists by name only; reading every entry for that was the cost this
    // read exists to avoid.
    [Fact]
    public async Task ReadAllWithoutEntriesAsync_EveryPlaylistByNameWithNoEntries()
    {
        var zed = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Zed" });
        await _repository.CreateAsync(new VisualisationPlaylist { Name = "alpha" });
        await _repository.ReplaceEntriesAsync(zed.Id, [new() { PresetName = "Z1" }]);

        var all = await _repository.ReadAllWithoutEntriesAsync();

        // The shipped playlists are migration-seeded with entries of their own.
        Assert.Equal(["Advanced Backgrounds", "alpha", "Basic Backgrounds", "Zed"], all.Select(p => p.Name));
        Assert.All(all, playlist => Assert.Empty(playlist.Entries));
    }

    [Fact]
    public async Task DeleteAsync_TakesTheEntriesWithIt()
    {
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });
        await _repository.ReplaceEntriesAsync(playlist.Id, [new() { PresetName = "A" }]);

        Assert.True(await _repository.DeleteAsync(playlist.Id));

        using var context = _factory.CreateDbContext();
        // Not Assert.Empty(): the seeded default playlist's own entries are still there.
        Assert.DoesNotContain(context.VisualisationEntries, e => e.VisualisationPlaylistId == playlist.Id);
    }

    [Fact]
    public async Task UpdateAsync_RenamesAndRefolds()
    {
        var playlist = await _repository.CreateAsync(new VisualisationPlaylist { Name = "Night" });

        await _repository.UpdateAsync(new VisualisationPlaylist { Id = playlist.Id, Name = "Späte Nacht", Shuffle = true });

        var stored = await _repository.ReadAsync(playlist.Id);
        Assert.Equal(("Späte Nacht", "spate nacht", true), (stored!.Name, stored.NameFolded, stored.Shuffle));
    }
}
