using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

// Runs against real SQLite: the provider refuses to ORDER BY a TimeSpan, which EF InMemory never does.
[Trait("Category", "Database")]
public class MediaRepositorySortTests : IDisposable
{
    private readonly string _dbPath;
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly MediaRepository _repository;

    public MediaRepositorySortTests()
    {
        _dbPath = TempSqliteFile.NewPath("khost-sort");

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

    [Theory]
    [InlineData("")]
    [InlineData("track")]
    public async Task SearchAsync_SortByDuration_OrdersByLengthWithUnknownFirst(string query)
    {
        await SeedAsync();

        var result = await _repository.SearchAsync(query, 1, 50, new SortDescriptor("duration"), MediaSearchOptions.AllTypes);

        Assert.Equal(["Track none", "Track short", "Track mid", "Track long"], result.Items.Select(m => m.Title));
    }

    [Theory]
    [InlineData("")]
    [InlineData("track")]
    public async Task SearchAsync_SortByDurationDescending_OrdersLongestFirst(string query)
    {
        await SeedAsync();

        var result = await _repository.SearchAsync(query, 1, 50, new SortDescriptor("duration", Descending: true), MediaSearchOptions.AllTypes);

        Assert.Equal(["Track long", "Track mid", "Track short", "Track none"], result.Items.Select(m => m.Title));
    }

    // Bundled SQLite lower() folds ASCII only, which would put every accented title after "Zz".
    [Theory]
    [InlineData("title", new[] { "Ábba", "ábel", "Éxito", "Zz" })]
    [InlineData("artist", new[] { "Zz", "Ábba", "ábel", "Éxito" })]
    public async Task ReadAllAsync_SortByTitleOrArtist_InFoldedOrder(string column, string[] titles)
    {
        await SeedAccentedAsync();

        var result = await _repository.ReadAllAsync(1, 0, new SortDescriptor(column), MediaSearchOptions.AllTypes);

        Assert.Equal(titles, result.Items.Select(m => m.Title));
    }

    [Fact]
    public async Task ReadAllAsync_DefaultSort_IsTitleInFoldedOrder()
    {
        await SeedAccentedAsync();

        var result = await _repository.ReadAllAsync(1, 0, sort: null, MediaSearchOptions.AllTypes);

        Assert.Equal(["Ábba", "ábel", "Éxito", "Zz"], result.Items.Select(m => m.Title));
    }

    [Fact]
    public async Task ReadAllByTypesAsync_IsTitleInFoldedOrder()
    {
        await SeedAccentedAsync();

        var result = await _repository.ReadAllByTypesAsync(MediaType.Karaoke);

        Assert.Equal(["Ábba", "ábel", "Éxito", "Zz"], result.Select(m => m.Title));
    }

    // Artists are a different permutation of the same names, so a title sort cannot pass for an artist sort.
    private async Task SeedAccentedAsync()
    {
        using var context = await _factory.CreateDbContextAsync();

        context.Media.AddRange(
            NewMedia("Zz", null, artist: "Ábba"),
            NewMedia("Éxito", null, artist: "Zz"),
            NewMedia("ábel", null, artist: "Éxito"),
            NewMedia("Ábba", null, artist: "ábel"));

        await context.SaveChangesAsync();
    }

    private async Task SeedAsync()
    {
        using var context = await _factory.CreateDbContextAsync();

        // Seeded out of order, and with a fractional second, so neither insertion order nor a
        // text comparison of the stored value can pass for the sort.
        context.Media.AddRange(
            NewMedia("Track mid", TimeSpan.FromSeconds(95.5)),
            NewMedia("Track long", TimeSpan.FromMinutes(12)),
            NewMedia("Track none", null),
            NewMedia("Track short", TimeSpan.FromSeconds(9)));

        await context.SaveChangesAsync();
    }

    private static Media NewMedia(string title, TimeSpan? duration, string artist = "Artist") => new()
    {
        Title = title,
        Artist = artist,
        FilePath = $"/library/{title}.mp4",
        Format = "mp4",
        Status = MediaStatus.Ready,
        Duration = duration,
    };
}
