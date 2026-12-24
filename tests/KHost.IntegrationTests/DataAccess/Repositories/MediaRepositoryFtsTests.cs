using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

[Trait("Category", "Database")]
public class MediaRepositoryFtsTests : IDisposable
{
    private readonly string _dbPath;
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly MediaRepository _repository;

    public MediaRepositoryFtsTests()
    {
        _dbPath = TempSqliteFile.NewPath("khost-fts");

        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite(TempSqliteFile.ConnectionString(_dbPath))
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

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
    public async Task SearchAsync_PartialTitleSubstring_ReturnsMatch()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("rhap");

        Assert.Equal(1, result.TotalCount);
        Assert.Single(result.Items);
        Assert.Equal("Bohemian Rhapsody", result.Items[0].Title);
    }

    [Fact]
    public async Task SearchAsync_ArtistMatch_ReturnsMatch()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("queen");

        Assert.Single(result.Items);
        Assert.Equal("Queen", result.Items[0].Artist);
    }

    [Fact]
    public async Task SearchAsync_MultipleTokens_AppliesAndAcrossColumns()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("queen bohem");

        Assert.Single(result.Items);
        Assert.Equal("Bohemian Rhapsody", result.Items[0].Title);
    }

    [Fact]
    public async Task SearchAsync_ApostropheInQuery_DoesNotThrow()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("don't");

        Assert.Single(result.Items);
        Assert.Equal("Don't Stop Believin'", result.Items[0].Title);
    }

    [Fact]
    public async Task SearchAsync_EmptyQuery_ReturnsAllRowsOrderedByTitle()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("");

        Assert.Equal(3, result.TotalCount);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal("Bohemian Rhapsody", result.Items[0].Title);
        Assert.Equal("Don't Stop Believin'", result.Items[1].Title);
        Assert.Equal("Sweet Caroline", result.Items[2].Title);
    }

    [Fact]
    public async Task SearchAsync_OnlyPunctuationQuery_FindsNothing()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("\"*()");

        // Stripping the metacharacters leaves nothing to match on. Handing back the whole library
        // reads as "everything matched" when in fact nothing was searched for.
        Assert.Equal(0, result.TotalCount);
    }

    [Fact]
    public async Task SearchAsync_StatusFilter_ExcludesNonMatchingStatuses()
    {
        await SeedDefaultLibraryAsync();
        await SeedAsync(MakeMedia("Killer Queen", "Queen", MediaStatus.Broken));

        var readyOnly = new MediaSearchOptions { Statuses = [MediaStatus.Ready] };
        var result = await _repository.SearchAsync("queen", pageNumber: 1, pageSize: 50, sort: null, options: readyOnly);

        Assert.Single(result.Items);
        Assert.Equal("Bohemian Rhapsody", result.Items[0].Title);
    }

    // Stripping the hyphen made "Track-004" search for "track004", which matches no trigram in
    // "track-004": the row was only reachable by typing "Track".
    [Fact]
    public async Task SearchAsync_HyphenatedTitle_IsFoundByTypingTheHyphen()
    {
        await SeedAsync(MakeMedia("Track-004", "Someone"));

        var result = await _repository.SearchAsync("Track-004");

        Assert.Equal("Track-004", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task SearchAsync_ArtistWithAHyphen_IsFoundByTypingIt()
    {
        await SeedAsync(MakeMedia("99 Problems", "Jay-Z"));

        var result = await _repository.SearchAsync("Jay-Z");

        Assert.Equal("99 Problems", Assert.Single(result.Items).Title);
    }

    // A quote is escaped by doubling it; dropping it instead ends the phrase early and quietly
    // widens the search to match the unquoted title too.
    [Fact]
    public async Task SearchAsync_QuoteInTheQuery_MatchesOnlyTheTitleThatHasOne()
    {
        await SeedAsync(
            MakeMedia("Say \"Hello\" Now", "Someone"),
            MakeMedia("Say Hello Now", "Someone"));

        var result = await _repository.SearchAsync("\"Hello\"");

        Assert.Equal("Say \"Hello\" Now", Assert.Single(result.Items).Title);
    }

    // Quoting rather than stripping means an operator character is literal, not syntax: this must
    // find nothing rather than throwing an FTS5 syntax error.
    [Fact]
    public async Task SearchAsync_QueryOfOperatorCharacters_DoesNotThrow()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("\"OR\" AND (x)");

        Assert.NotNull(result);
    }

    // Paging put LIMIT/OFFSET outside the raw FTS query with no ORDER BY, so a second page could
    // repeat or skip rows the first already showed.
    [Fact]
    public async Task SearchAsync_PagingTheSameQuery_CoversEveryRowExactlyOnce()
    {
        await SeedAsync([.. Enumerable.Range(1, 25).Select(i => MakeMedia($"Chorus Number {i:00}", "The Band"))]);

        var seen = new List<string>();

        for (var page = 1; page <= 5; page++)
        {
            var result = await _repository.SearchAsync("chorus", page, pageSize: 5);

            Assert.Equal(25, result.TotalCount);
            seen.AddRange(result.Items.Select(m => m.Title));
        }

        Assert.Equal(25, seen.Count);
        Assert.Equal(25, seen.Distinct().Count());
    }

    [Fact]
    public async Task SearchAsync_PageSize_IsHonoured()
    {
        await SeedAsync([.. Enumerable.Range(1, 12).Select(i => MakeMedia($"Chorus Number {i:00}", "The Band"))]);

        var result = await _repository.SearchAsync("chorus", pageNumber: 1, pageSize: 5);

        Assert.Equal(5, result.Items.Count);
        Assert.Equal(12, result.TotalCount);
    }

    // The status filter has to narrow the count as well as the page, or the caller pages past the
    // last row it can actually be shown.
    [Fact]
    public async Task SearchAsync_StatusFilter_NarrowsTheTotalCountToo()
    {
        await SeedAsync(
            MakeMedia("Chorus One", "The Band"),
            MakeMedia("Chorus Two", "The Band", MediaStatus.Broken));

        var readyOnly = new MediaSearchOptions { Statuses = [MediaStatus.Ready] };
        var result = await _repository.SearchAsync("chorus", pageNumber: 1, pageSize: 50, sort: null, options: readyOnly);

        Assert.Equal(1, result.TotalCount);
        Assert.Equal("Chorus One", Assert.Single(result.Items).Title);
    }

    // With no sort asked for, relevance IS the order. Titles chosen so bm25 and the default
    // alphabetical sort disagree: fall back to the default and the best match comes back last.
    [Fact]
    public async Task SearchAsync_WithNoSort_ReturnsTheBestMatchFirst()
    {
        await SeedAsync(
            MakeMedia("Aaa Chorus Number Twelve With Several More Trailing Words", "The Band"),
            MakeMedia("Zzz Chorus", "The Band"));

        var result = await _repository.SearchAsync("chorus");

        Assert.Equal("Zzz Chorus", result.Items[0].Title);
    }

    [Fact]
    public async Task SearchAsync_NoMatch_ReturnsEmptyResult()
    {
        await SeedDefaultLibraryAsync();

        var result = await _repository.SearchAsync("zzzunmatched");

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task SearchAsync_DeletedRow_NoLongerReturned()
    {
        await SeedDefaultLibraryAsync();
        Guid rhapsodyId;

        using (var ctx = await _factory.CreateDbContextAsync())
        {
            var rhapsody = ctx.Media.Single(m => m.Title == "Bohemian Rhapsody");
            rhapsodyId = rhapsody.Id;
            Assert.Equal(1, await FtsRowsAsync(ctx, rhapsodyId));
            ctx.Media.Remove(rhapsody);
            await ctx.SaveChangesAsync();
        }

        var result = await _repository.SearchAsync("rhap");

        Assert.Equal(0, result.TotalCount);
        // The search joins the index back to Media, so it hides a leftover index row: count it directly.
        using (var ctx = await _factory.CreateDbContextAsync())
            Assert.Equal(0, await FtsRowsAsync(ctx, rhapsodyId));
    }

    private static Task<long> FtsRowsAsync(DefaultContext ctx, Guid mediaId) =>
        ctx.Database
            .SqlQuery<long>($"""SELECT COUNT(*) AS "Value" FROM "media_fts" WHERE "media_id" = {mediaId}""")
            .SingleAsync();

    [Fact]
    public async Task SearchAsync_UpdatedRow_ReflectsNewTitle()
    {
        await SeedDefaultLibraryAsync();

        using (var ctx = await _factory.CreateDbContextAsync())
        {
            var rhapsody = ctx.Media.Single(m => m.Title == "Bohemian Rhapsody");
            rhapsody.Title = "Killer Queen";
            ctx.Media.Update(rhapsody);
            await ctx.SaveChangesAsync();
        }

        var oldQuery = await _repository.SearchAsync("rhap");
        Assert.Equal(0, oldQuery.TotalCount);

        var newQuery = await _repository.SearchAsync("killer");
        Assert.Equal(1, newQuery.TotalCount);
        Assert.Equal("Killer Queen", newQuery.Items[0].Title);
    }

    private Task SeedDefaultLibraryAsync()
        => SeedAsync(
            MakeMedia("Bohemian Rhapsody", "Queen"),
            MakeMedia("Don't Stop Believin'", "Journey"),
            MakeMedia("Sweet Caroline", "Neil Diamond"));

    private async Task SeedAsync(params Media[] media)
    {
        using var context = await _factory.CreateDbContextAsync();
        context.Media.AddRange(media);
        await context.SaveChangesAsync();
    }

    private static Media MakeMedia(string title, string artist, MediaStatus status = MediaStatus.Ready) => new()
    {
        Title = title,
        Artist = artist,
        FilePath = $"/library/{Guid.NewGuid():N}.mp4",
        Format = "mp4",
        Status = status,
    };
}
