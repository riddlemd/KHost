using System.Data.Common;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

[Trait("Category", "Database")]
public class MediaRepositoryPathDedupTests : IDisposable
{
    // Windows and default macOS volumes treat paths case-insensitively; Linux does not, and the
    // repository matches that, so the expected result flips per platform.
    private static bool FoldsCase => !OperatingSystem.IsLinux();

    private readonly string _dbPath;
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly MediaRepository _repository;
    private readonly QueryRecorder _queries = new();

    public MediaRepositoryPathDedupTests()
    {
        _dbPath = TempSqliteFile.NewPath("khost-dedup");

        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite(TempSqliteFile.ConnectionString(_dbPath))
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                   .AddInterceptors(_queries));

        var provider = services.BuildServiceProvider();
        _factory = provider.GetRequiredService<IDbContextFactory<DefaultContext>>();

        using var context = _factory.CreateDbContext();
        context.Database.Migrate();

        _repository = new MediaRepository(_factory, NullLogger<BaseRepository<Media>>.Instance);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath))
                TempSqliteFile.Delete(_dbPath);
        }
        catch
        {
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_ReturnsEmpty_WhenInputIsEmpty()
    {
        await SeedAsync(MakeMedia("/library/song.mp4"));

        var result = await _repository.GetExistingFilePathsAsync([]);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_FindsExactPath()
    {
        await SeedAsync(MakeMedia("/library/song.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/song.mp4"]);

        Assert.Contains("/library/song.mp4", result);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_ReturnsOnlyRequestedPaths()
    {
        await SeedAsync(
            MakeMedia("/library/a.mp4"),
            MakeMedia("/library/b.mp4"),
            MakeMedia("/library/c.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/b.mp4"]);

        Assert.Single(result);
        Assert.Contains("/library/b.mp4", result);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_FindsAsciiCaseVariant_WhenPlatformFoldsCase()
    {
        await SeedAsync(MakeMedia("/library/song.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/SONG.mp4"]);

        Assert.Equal(FoldsCase, result.Count == 1);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_FindsNonAsciiCaseVariant_WhenStoredPathIsUppercase()
    {
        // SQLite's lower() folds ASCII only and leaves Ö alone while .NET folds it to ö, so the
        // row is missed, the file re-imports, and the unique index on FilePath rejects it.
        await SeedAsync(MakeMedia("/library/SÖNG.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/söng.mp4"]);

        Assert.Equal(FoldsCase, result.Count == 1);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_FindsNonAsciiCaseVariant_WhenStoredPathIsLowercase()
    {
        // The mirror of the case above, which happens to work even with SQL-side folding because
        // lowering an already-lowercase ö is a no-op. Pinned so a fix can't regress one direction.
        await SeedAsync(MakeMedia("/library/söng.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/SÖNG.mp4"]);

        Assert.Equal(FoldsCase, result.Count == 1);
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_ReturnedSetMatchesTheCallersInputCasing()
    {
        // MediaImportService filters with existing.Contains(inputPath), so the returned set's
        // comparer, not just its contents, decides whether a file is treated as new.
        await SeedAsync(MakeMedia("/library/SÖNG.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/söng.mp4"]);

        Assert.Equal(FoldsCase, result.Contains("/library/söng.mp4"));
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_FindsCaseVariant_WhenPathHoldsAnEmoji()
    {
        // An emoji is two UTF-16 chars but one SQLite character, so a length prefilter has to
        // count the way SQLite does or this row is skipped and the file re-imports.
        await SeedAsync(MakeMedia("/library/😀 SONG.mp4"), MakeMedia("/library/other.mp4"));

        var result = await _repository.GetExistingFilePathsAsync(["/library/😀 song.mp4", "/library/missing.mp4"]);

        Assert.Equal(FoldsCase, result.SetEquals(["/library/😀 song.mp4"]));
    }

    [Fact]
    public async Task FindByFilePathAsync_CaseVariant_WhenPathHoldsAnEmoji_MatchesOnlyWhenPlatformFoldsCase()
    {
        await SeedAsync(MakeMedia("/library/😀 song.mp4"));

        var result = await _repository.FindByFilePathAsync("/library/😀 SONG.mp4");

        Assert.Equal(FoldsCase, result is not null);
    }

    [Fact]
    public async Task FindByFilePathAsync_ExactPath_ReturnsTheRow()
    {
        await SeedAsync(MakeMedia("/library/song.mp4"));

        var result = await _repository.FindByFilePathAsync("/library/song.mp4");

        Assert.NotNull(result);
        Assert.Equal("/library/song.mp4", result!.FilePath);
    }

    [Fact]
    public async Task FindByFilePathAsync_NoMatchingRow_ReturnsNull()
    {
        await SeedAsync(MakeMedia("/library/song.mp4"));

        var result = await _repository.FindByFilePathAsync("/library/other.mp4");

        Assert.Null(result);
    }

    [Fact]
    public async Task FindByFilePathAsync_CaseVariant_MatchesOnlyWhenPlatformFoldsCase()
    {
        await SeedAsync(MakeMedia("/library/song.mp4"));

        var result = await _repository.FindByFilePathAsync("/library/SONG.mp4");

        Assert.Equal(FoldsCase, result is not null);
    }

    /// <summary>A song a provider fetches is looked up by its path first; that lookup seeks an index
    /// rather than reading every row of the library, on every platform.</summary>
    [Fact]
    public async Task FindByFilePathAsync_SeeksAPathIndex_RatherThanScanningTheLibrary()
    {
        await SeedAsync(MakeMedia("/library/söng.mp4"), MakeMedia("/library/other.mp4"));
        _queries.Clear();

        await _repository.FindByFilePathAsync("/library/SÖNG.mp4");

        await AssertEveryMediaReadSeeksAPathIndexAsync();
    }

    [Fact]
    public async Task GetExistingFilePathsAsync_SeeksAPathIndex_RatherThanScanningTheLibrary()
    {
        await SeedAsync(MakeMedia("/library/söng.mp4"), MakeMedia("/library/other.mp4"));
        _queries.Clear();

        await _repository.GetExistingFilePathsAsync(["/library/SÖNG.mp4", "/library/missing.mp4"]);

        await AssertEveryMediaReadSeeksAPathIndexAsync();
    }

    /// <summary>The importer checks a batch at a time, but a folder listing asks about all of its files at
    /// once. EF Core 10 sends one variable per item, and forty thousand is past SQLite's 32,766 limit,
    /// so the repository asks in lookups of 500; unsliced, this throws "too many SQL variables".</summary>
    [Fact]
    public async Task GetExistingFilePathsAsync_FortyThousandPaths_AreAskedInSlicesUnderTheVariableLimit()
    {
        await SeedAsync(MakeMedia("/library/song-39999.mp4"), MakeMedia("/library/other.mp4"));
        var wanted = Enumerable.Range(0, 40_000).Select(i => $"/library/song-{i}.mp4");

        var existing = await _repository.GetExistingFilePathsAsync(wanted);

        Assert.Equal(["/library/song-39999.mp4"], existing);
    }

    /// <summary>As for paths: forty thousand sizes are asked in lookups of 500, under SQLite's variable
    /// limit.</summary>
    [Fact]
    public async Task GetByFileSizesAsync_FortyThousandSizes_AreAskedInSlicesUnderTheVariableLimit()
    {
        var sized = MakeMedia("/library/sized.mp4");
        sized.FileSize = 39_999;
        await SeedAsync(sized, MakeMedia("/library/unsized.mp4"));

        var rows = await _repository.GetByFileSizesAsync(Enumerable.Range(0, 40_000).Select(i => (long)i));

        Assert.Equal(["/library/sized.mp4"], rows.Select(row => row.FilePath));
    }

    /// <summary>A file moved to a new path is found by the new path, in any case the platform
    /// allows, and no longer by the old one.</summary>
    [Fact]
    public async Task FindByFilePathAsync_AfterThePathChanges_FindsTheNewPathOnly()
    {
        var media = MakeMedia("/library/Old Name.mp4");
        await SeedAsync(media);

        media.FilePath = "/library/Ñew Name.mp4";
        await _repository.UpdateAsync(media);

        Assert.Null(await _repository.FindByFilePathAsync("/library/Old Name.mp4"));
        Assert.Equal(media.Id, (await _repository.FindByFilePathAsync("/library/Ñew Name.mp4"))?.Id);
        Assert.Equal(FoldsCase, await _repository.FindByFilePathAsync("/library/ñEW NAME.mp4") is not null);
    }

    private async Task AssertEveryMediaReadSeeksAPathIndexAsync()
    {
        var plans = await _queries.PlansAsync(TempSqliteFile.ConnectionString(_dbPath));
        Assert.NotEmpty(plans);

        foreach (var plan in plans)
        {
            var shown = string.Join(" | ", plan);
            Assert.DoesNotContain(plan, line => line.StartsWith("SCAN m", StringComparison.Ordinal) || line.StartsWith("SCAN Media", StringComparison.Ordinal));
            Assert.True(plan.Any(line => line.StartsWith("SEARCH", StringComparison.Ordinal) && line.Contains("USING INDEX IX_Media_FilePath", StringComparison.Ordinal)
                    || line.Contains("USING COVERING INDEX IX_Media_FilePath", StringComparison.Ordinal)),
                $"Expected a seek on a path index, got: {shown}");
        }
    }

    private async Task SeedAsync(params Media[] media)
    {
        using var context = await _factory.CreateDbContextAsync();
        context.Media.AddRange(media);
        await context.SaveChangesAsync();
    }

    private static Media MakeMedia(string filePath) => new()
    {
        Title = Path.GetFileNameWithoutExtension(filePath),
        Artist = "Test Artist",
        FilePath = filePath,
        Format = "mp4",
        Status = MediaStatus.Ready,
    };

    /// <summary>Keeps every read the repository sends, so a test can ask SQLite how it ran each one.</summary>
    private sealed class QueryRecorder : DbCommandInterceptor
    {
        private readonly List<(string Sql, (string Name, object? Value)[] Parameters)> _reads = [];

        public void Clear()
        {
            lock (_reads) _reads.Clear();
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        private void Record(DbCommand command)
        {
            if (!command.CommandText.Contains("\"Media\"", StringComparison.Ordinal)) return;
            var parameters = command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToArray();
            lock (_reads) _reads.Add((command.CommandText, parameters));
        }

        /// <summary>SQLite's plan for each recorded read, one detail line per step.</summary>
        public async Task<List<List<string>>> PlansAsync(string connectionString)
        {
            (string Sql, (string Name, object? Value)[] Parameters)[] reads;
            lock (_reads) reads = [.. _reads];

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            var plans = new List<List<string>>();
            foreach (var (sql, parameters) in reads)
            {
                await using var explain = connection.CreateCommand();
#pragma warning disable CA2100 // the repository's own SQL, replayed
                explain.CommandText = "EXPLAIN QUERY PLAN " + sql;
#pragma warning restore CA2100
                foreach (var (name, value) in parameters)
                    explain.Parameters.AddWithValue(name, value ?? DBNull.Value);

                var lines = new List<string>();
                await using var reader = await explain.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    lines.Add(reader.GetString(3));
                plans.Add(lines);
            }

            return plans;
        }
    }
}
