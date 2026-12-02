using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using KHost.Abstractions.Models;
using KHost.Common.Media;
using KHost.DataAccess.Contexts;
using KHost.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

internal class MediaRepository : BaseSearchableRepository<Media, MediaSearchOptions>, IMediaRepository
{
    private const int TrigramLength = 3;

    // Only the quote. Every other FTS5 operator character is inert inside a quoted phrase;
    // stripping them instead made a hyphenated title unsearchable by its own name.
    private const char FtsQuote = '"';

    // Shared by every raw-SQL search path; {0} is the FTS match expression, appended text (if
    // any) is the type/status filter that cannot be pushed into the join itself.
    private const string FtsJoinAndMatchSql = """
        FROM "Media" AS m
        INNER JOIN "media_fts" AS f ON f."media_id" = m."Id"
        WHERE "media_fts" MATCH {0}
        """;

    // Linux filesystems are case-sensitive; Windows and default macOS volumes are not. Folding case
    // on Linux would treat Song.mp4 and song.mp4 as the same file and silently drop one on import.
    private static readonly bool _caseSensitivePaths = OperatingSystem.IsLinux();

    private static readonly IReadOnlyDictionary<string, Expression<Func<Media, object>>> _sortColumns =
        new Dictionary<string, Expression<Func<Media, object>>>
        {
            ["title"] = m => EF.Property<string>(m, EntityFolding.TitleFolded),
            ["artist"] = m => EF.Property<string>(m, EntityFolding.ArtistFolded),
            ["format"] = m => m.Format,
            ["dateAdded"] = m => m.DateAdded,
            ["status"] = m => m.Status,
            ["duration"] = m => SqliteSortKeys.TimeSpanText(m.Duration),
        };

    public MediaRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<BaseRepository<Media>> logger)
        : base(contextFactory, logger)
    {

    }

    public async Task<HashSet<string>> GetExistingFilePathsAsync(IEnumerable<string> filePaths)
    {
        var comparer = _caseSensitivePaths ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var wanted = new HashSet<string>(filePaths, comparer);
        if (wanted.Count == 0)
            return [];

        using var context = await ContextFactory.CreateDbContextAsync();

        // Byte-exact is both what a case-sensitive filesystem means and what SQLite's default
        // BINARY collation does, so the unique index on FilePath serves this query directly.
        if (_caseSensitivePaths)
        {
            var lookup = wanted.ToList();
            var exact = await context.Media
                .Where(m => lookup.Contains(m.FilePath))
                .Select(m => m.FilePath)
                .ToListAsync();

            return new HashSet<string>(exact, comparer);
        }

        // Bundled SQLite (e_sqlite3, no ICU) folds ASCII only, so "SÖNG.mp4" would not match a
        // scanned "söng.mp4" and the re-import would trip the unique index. Let .NET compare, but
        // only the rows of a wanted length: case-folding never changes a path's length, so SQLite
        // drops the rest without sending every path in the library over.
        var lengths = wanted.Select(CharacterCount).Distinct().ToList();
        var found = new HashSet<string>(comparer);
        await foreach (var stored in context.Media
            .Where(m => lengths.Contains(m.FilePath.Length))
            .Select(m => m.FilePath)
            .AsAsyncEnumerable())
        {
            if (wanted.Contains(stored))
                found.Add(stored);
        }

        return found;
    }

    public async Task<Media?> FindByFilePathAsync(string filePath)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        if (_caseSensitivePaths)
            return await context.Media.FirstOrDefaultAsync(m => m.FilePath == filePath);

        // Same reasoning as GetExistingFilePathsAsync: bundled SQLite folds ASCII only, so this
        // has to compare in .NET rather than push a lower() down into the query. Only Id and
        // FilePath of the rows with this path's length are pulled over; the full row is loaded
        // once a match is found.
        var length = CharacterCount(filePath);
        await foreach (var candidate in context.Media
            .Where(m => m.FilePath.Length == length)
            .Select(m => new { m.Id, m.FilePath })
            .AsAsyncEnumerable())
        {
            if (string.Equals(candidate.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                return await context.Media.FirstOrDefaultAsync(m => m.Id == candidate.Id);
        }

        return null;
    }

    // SQLite's length() counts characters (code points), not UTF-16 chars, so an emoji is one.
    private static int CharacterCount(string path) => path.EnumerateRunes().Count();

    public async Task<IReadOnlyList<Media>> GetByFileSizesAsync(IEnumerable<long> sizes)
    {
        var wanted = sizes.Distinct().ToList();
        if (wanted.Count == 0)
            return [];

        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.Media
            .Where(m => m.FileSize != null && wanted.Contains(m.FileSize.Value))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Media>> ReadManyAsync(IEnumerable<Guid> ids)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0)
            return [];

        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.Media
            .Where(m => wanted.Contains(m.Id))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Media>> ReadWithFileLifetimeAsync()
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.Media
            .Where(m => m.IsEphemeral || m.IsSingleUse)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Media>> GetWithoutFileSizeAsync()
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // Not a row whose file is away by design (fetched again when queued) or still arriving:
        // with nothing to measure it stayed unsized and was loaded again on every import.
        return await context.Media
            .Where(m => m.FileSize == null
                        && m.Status != MediaStatus.NotDownloaded
                        && !MediaStatuses.Acquiring.Contains(m.Status))
            .ToListAsync();
    }

    public async Task UpdateFingerprintsAsync(IEnumerable<Media> media)
    {
        var rows = media.ToList();
        if (rows.Count == 0)
            return;

        using var context = await ContextFactory.CreateDbContextAsync();

        // Marking single properties rather than calling Update: the context is NoTracking, so a
        // whole-entity update would write back stale copies of every other column.
        foreach (var row in rows)
        {
            var entry = context.Attach(row);
            entry.Property(m => m.FileSize).IsModified = true;
            entry.Property(m => m.SampledHash).IsModified = true;
            entry.Property(m => m.ContentHash).IsModified = true;
        }

        try
        {
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "EF SaveChanges failed updating fingerprints for {Count} media rows", rows.Count);
            throw;
        }
    }

    private static IQueryable<Media> ApplyTypeAndStatus(IQueryable<Media> queryable, MediaSearchOptions? options)
    {
        options ??= MediaSearchOptions.Default;

        if (options.Types is { Length: > 0 } types)
            queryable = queryable.Where(m => types.Contains(m.Type));

        var statuses = options.Statuses;
        if (statuses?.Count > 0)
            queryable = queryable.Where(m => statuses.Contains(m.Status));

        return queryable;
    }

    public override Task<PaginatedResult<Media>> ReadAllAsync(int pageNumber, int pageSize, SortDescriptor? sort)
        => ReadAllAsync(pageNumber, pageSize, sort, options: null);

    public async Task<PaginatedResult<Media>> ReadAllAsync(int pageNumber, int pageSize, SortDescriptor? sort, MediaSearchOptions? options)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // Filtered before the count as well as the page: a total that counts ads would page the
        // library past its own last row.
        var queryable = ApplyTypeAndStatus(context.Media, options);

        var totalCount = await queryable.CountAsync();

        var items = await PaginationComponent
            .Paginate(ApplySort(queryable, sort), pageNumber, pageSize)
            .ToListAsync();

        return PaginationComponent.BuildResult(items, totalCount, pageNumber, pageSize);
    }

    public async Task<IReadOnlyList<Media>> ReadAllByTypesAsync(params MediaType[] types)
    {
        if (types.Length == 0)
            return [];

        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.Media
            .Where(m => types.Contains(m.Type))
            .OrderBy(m => EF.Property<string>(m, EntityFolding.TitleFolded))
            .ToListAsync();
    }

    public override async Task<bool> HasAnyAsync()
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // A library holding nothing but ads is still a host with no songs to sing, which is what
        // the setup wizard is asking about.
        return await context.Media.AnyAsync(m => m.Type == MediaType.Karaoke);
    }

    // Media queries fold exactly the way media rows were folded on the way in.
    protected override Func<string?, string> Folder => EntityFolding.FoldMedia;

    protected override IReadOnlyDictionary<string, Expression<Func<Media, object>>> SortColumns => _sortColumns;
    protected override Expression<Func<Media, object>> DefaultSortExpression => m => EF.Property<string>(m, EntityFolding.TitleFolded);

    protected override IQueryable<Media> ApplySearchFilters(IQueryable<Media> queryable, string query, MediaSearchOptions? options)
    {
        // Null, which the plain and sort-only overloads pass, lands on the default, karaoke:
        // forgetting to pass options narrows the result, not widens it.
        queryable = ApplyTypeAndStatus(queryable, options);

        // Only reached when the query cannot go to FTS: a term too short for the trigram index,
        // or one left empty once the metacharacters were stripped.
        if (string.IsNullOrWhiteSpace(query))
            return queryable;

        return queryable.Where(m => EF.Functions.Like(EF.Property<string>(m, EntityFolding.SearchFolded), FoldedContainsPattern(query), "\\"));
    }

    /// <summary>SQL twin of <see cref="ApplyTypeAndStatus"/> for the FTS path; cannot compose LINQ.</summary>
    /// <remarks>Interpolating is safe: both values are our own enum members, never input.</remarks>
    private static string BuildOptionFilterSql(MediaSearchOptions? options)
    {
        options ??= MediaSearchOptions.Default;

        var sql = string.Empty;

        if (options.Types is { Length: > 0 } types)
            sql += $" AND m.\"Type\" IN ({string.Join(',', types.Select(t => (int)t))})";

        if (options.Statuses is { Count: > 0 } statuses)
            sql += $" AND m.\"Status\" IN ({string.Join(',', statuses.Select(s => (int)s))})";

        return sql;
    }

    /// <summary>Relevance-ranked search, filtered and paged inside the one query that ranks it.</summary>
    /// <remarks>Composing LINQ on top loses ORDER BY, so a later page can repeat or skip rows.</remarks>
    private async Task<PaginatedResult<Media>> SearchRankedAsync(
        string match, string query, int pageNumber, int pageSize, MediaSearchOptions? options)
    {
        var (page, size) = PaginationComponent.Normalize(pageNumber, pageSize);
        var filters = BuildOptionFilterSql(options);

        var countSql = $$"""
            SELECT COUNT(*) AS "Value"
            {{FtsJoinAndMatchSql}}{{filters}}
            """;

        var pageSql = $$"""
            SELECT m.*
            {{FtsJoinAndMatchSql}}{{filters}}
            ORDER BY bm25("media_fts")
            LIMIT {1} OFFSET {2}
            """;

        using var context = await ContextFactory.CreateDbContextAsync();

        var totalCount = await context.Database.SqlQueryRaw<int>(countSql, match).SingleAsync();

        var items = await context.Media
            .FromSqlRaw(pageSql, match, size, (page - 1) * size)
            .AsNoTracking()
            .ToListAsync();

        Logger.LogDebug("MediaRepository ranked search q={Query} match={Match} results={ResultCount}",
            query, match, totalCount);

        return PaginationComponent.BuildResult(items, totalCount, page, size);
    }

    public override async Task<PaginatedResult<Media>> SearchAsync(string query, int pageNumber, int pageSize, SortDescriptor? sort, MediaSearchOptions? options)
    {
        var match = BuildFtsMatchExpression(query);

        if (match is null)
            return await base.SearchAsync(query, pageNumber, pageSize, sort, options);

        // An explicit sort supersedes relevance rather than combining with it (bm25 could only
        // break ties within it), but with no sort the ranking is the order, paged in this query.
        if (sort is null)
            return await WithSearchDurationRecordedAsync(
                () => SearchRankedAsync(match, query, pageNumber, pageSize, options));

        return await WithSearchDurationRecordedAsync(async () =>
        {
            var sql = $$"""
                SELECT m.*
                {{FtsJoinAndMatchSql}}
                """;

            using var context = await ContextFactory.CreateDbContextAsync();

            IQueryable<Media> queryable = context.Media
                .FromSqlRaw(sql, match)
                .AsNoTracking();

            // The FTS join matches on text alone and knows nothing of type, so the filter is
            // composed onto the raw query the same way the other paths apply it.
            queryable = ApplyTypeAndStatus(queryable, options);

            queryable = ApplySort(queryable, sort);

            var totalCount = await queryable.CountAsync();

            var items = await PaginationComponent
                .Paginate(queryable, pageNumber, pageSize)
                .ToListAsync();

            Logger.LogDebug("MediaRepository.SearchAsync q={Query} match={Match} sort={Sort} results={ResultCount} usedFts=true",
                query, match, sort?.Column, totalCount);

            return PaginationComponent.BuildResult(items, totalCount, pageNumber, pageSize);
        });
    }

    /// <summary>Times a search path and records it under one metric shape, shared by every FTS
    /// caller so the stopwatch and the tag pair are written in exactly one place.</summary>
    private static async Task<PaginatedResult<Media>> WithSearchDurationRecordedAsync(
        Func<Task<PaginatedResult<Media>>> search)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            return await search();
        }
        finally
        {
            KHostMetrics.SearchDuration.Record(sw.ElapsedMilliseconds,
                new KeyValuePair<string, object?>("entity", nameof(Media)),
                new KeyValuePair<string, object?>("used_fts", true));
        }
    }

    private string? BuildFtsMatchExpression(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        // Folded exactly the way the indexed text was: the index holds SearchFolded, so a query
        // matches by being reduced with the same rules, not by either side being clever.
        var folded = Folder(query);

        var tokens = folded
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // The trigram index cannot represent a term shorter than three characters, so a query with
        // one would match nothing at all rather than too much. Hand those to the substring search.
        if (tokens.Length == 0 || Array.Exists(tokens, token => token.Length < TrigramLength))
            return null;

        // Each token becomes a quoted phrase, so punctuation a host typed is matched literally rather
        // than read as syntax; a quote inside one is doubled, which is how FTS5 spells a literal quote.
        return string.Join(' ', tokens.Select(token =>
            $"{FtsQuote}{token.Replace("\"", "\"\"")}{FtsQuote}"));
    }
}
