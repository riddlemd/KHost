using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using KHost.DataAccess.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Migrations;

// MIGRATION: tests of FoldUnfoldedMediaPathsAsync (rows written before 2.6.0); remove with it (no supported update path before 2.6.0)
/// <summary>A library made before media paths had a folded copy upgrades with every path findable:
/// the migration adds the column empty and the start-up pass fills it.</summary>
[Trait("Category", "Database")]
public class MediaFilePathFoldedTests : IDisposable
{
    private const string BeforeFoldedPaths = "20261216040401_VenueLyricWordFilter";

    // Windows and default macOS volumes treat paths case-insensitively; Linux does not.
    private static bool FoldsCase => !OperatingSystem.IsLinux();

    private readonly string _dbPath = TempSqliteFile.NewPath("khost-folded-paths");
    private readonly IDbContextFactory<DefaultContext> _factory;

    public MediaFilePathFoldedTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(o =>
            o.UseSqlite(TempSqliteFile.ConnectionString(_dbPath)).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));
        _factory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<DefaultContext>>();
    }

    public void Dispose()
    {
        TempSqliteFile.Delete(_dbPath);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Upgrade_ThenStartUp_FillsTheFoldedPathOfEveryOlderRow()
    {
        await MigrateToAsync(BeforeFoldedPaths);
        await InsertOldRowAsync("/library/SÖNG.mp4");
        await InsertOldRowAsync("/library/plain.mp4");

        await MigrateToLatestAsync();
        await CreateInitializer().InitializeAsync();

        var folded = await FoldedPathsAsync();
        Assert.Equal("/LIBRARY/SÖNG.MP4", folded["/library/SÖNG.mp4"]);
        Assert.Equal("/LIBRARY/PLAIN.MP4", folded["/library/plain.mp4"]);
    }

    [Fact]
    public async Task Upgrade_ThenStartUp_AnOlderRowIsFoundByItsPathInAnyCaseThePlatformAllows()
    {
        await MigrateToAsync(BeforeFoldedPaths);
        await InsertOldRowAsync("/library/SÖNG.mp4");

        await MigrateToLatestAsync();
        await CreateInitializer().InitializeAsync();

        var repository = new MediaRepository(_factory, NullLogger<BaseRepository<Media>>.Instance);
        Assert.NotNull(await repository.FindByFilePathAsync("/library/SÖNG.mp4"));
        Assert.Equal(FoldsCase, await repository.FindByFilePathAsync("/library/söng.mp4") is not null);
        Assert.Equal(FoldsCase, (await repository.GetExistingFilePathsAsync(["/library/söng.mp4"])).Count == 1);
    }

    /// <summary>The pass runs on every start, so a second run must find nothing left to write.</summary>
    [Fact]
    public async Task StartUpPass_SecondRun_WritesNothing()
    {
        await MigrateToAsync(BeforeFoldedPaths);
        await InsertOldRowAsync("/library/SÖNG.mp4");
        await MigrateToLatestAsync();
        var initializer = CreateInitializer();

        Assert.Equal(1, await initializer.FoldUnfoldedMediaPathsAsync());
        Assert.Equal(0, await initializer.FoldUnfoldedMediaPathsAsync());
    }

    [Fact]
    public async Task Downgrade_DropsTheColumn_AndKeepsTheRows()
    {
        await MigrateToLatestAsync();
        await using (var context = await _factory.CreateDbContextAsync())
        {
            context.Media.Add(new Media { FilePath = "/library/song.mp4", Title = "Song", Artist = "Artist", Format = "mp4" });
            await context.SaveChangesAsync();
        }

        await MigrateToAsync(BeforeFoldedPaths);

        var columns = await ColumnNamesAsync();
        Assert.DoesNotContain("FilePathFolded", columns);
        Assert.Equal(1, await ScalarAsync("""SELECT COUNT(*) FROM "Media" WHERE "FilePath" = '/library/song.mp4'"""));
    }

    private DatabaseInitializer CreateInitializer()
    {
        var playlists = Substitute.For<IVisualisationPlaylistService>();
        playlists.ReadWithEntriesAsync(Arg.Any<Guid>()).Returns(call => new VisualisationPlaylist { Id = call.Arg<Guid>(), Name = "Shipped" });
        return new DatabaseInitializer(_factory, NullLogger<DatabaseInitializer>.Instance, playlists, Substitute.For<IVisualiserPresetService>());
    }

    private async Task MigrateToAsync(string migration)
    {
        await using var context = await _factory.CreateDbContextAsync();
        await context.GetService<IMigrator>().MigrateAsync(migration);
    }

    private async Task MigrateToLatestAsync()
    {
        await using var context = await _factory.CreateDbContextAsync();
        await context.Database.MigrateAsync();
    }

    /// <summary>Writes a row the way the older schema stored it, filling every required column it had.</summary>
    private async Task InsertOldRowAsync(string filePath)
    {
        var required = new List<(string Name, string Type)>();
        await using (var context = await _factory.CreateDbContextAsync())
        {
            var connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """PRAGMA table_info("Media")""";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var notNull = reader.GetInt32(3) == 1;
                var hasDefault = !reader.IsDBNull(4);
                if (notNull && !hasDefault)
                    required.Add((reader.GetString(1), reader.GetString(2)));
            }
        }

        string Value(string name, string type) => name switch
        {
            "Id" => $"'{Guid.NewGuid().ToString().ToUpperInvariant()}'",
            "FilePath" => $"'{filePath}'",
            "DateAdded" => "'2026-12-01 20:00:00'",
            "Duration" => "'00:03:30'",
            _ when type.Contains("INT", StringComparison.OrdinalIgnoreCase) => "0",
            _ when type.Contains("REAL", StringComparison.OrdinalIgnoreCase) => "0",
            _ => "''",
        };

        var names = string.Join(", ", required.Select(c => $"\"{c.Name}\""));
        var values = string.Join(", ", required.Select(c => Value(c.Name, c.Type)));
        await using var insert = await _factory.CreateDbContextAsync();
#pragma warning disable EF1002 // test-only literals, no user input
        await insert.Database.ExecuteSqlRawAsync($"""INSERT INTO "Media" ({names}) VALUES ({values})""");
#pragma warning restore EF1002
    }

    private async Task<Dictionary<string, string>> FoldedPathsAsync()
    {
        await using var context = await _factory.CreateDbContextAsync();
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT "FilePath", "FilePathFolded" FROM "Media" """;
        var result = new Dictionary<string, string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }

    private async Task<List<string>> ColumnNamesAsync()
    {
        await using var context = await _factory.CreateDbContextAsync();
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """PRAGMA table_info("Media")""";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(1));
        return names;
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var context = await _factory.CreateDbContextAsync();
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // fixed queries above, no user input
        command.CommandText = sql;
#pragma warning restore CA2100
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
