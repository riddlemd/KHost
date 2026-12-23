using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

[Trait("Category", "Database")]
public class MediaRepositoryDeleteTests : IDisposable
{
    private readonly string _dbPath;
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly MediaRepository _repository;

    public MediaRepositoryDeleteTests()
    {
        _dbPath = TempSqliteFile.NewPath("khost-del");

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
    public async Task DeleteAsync_RemovesTheRow()
    {
        var media = await SeedAsync();

        var deleted = await _repository.DeleteAsync(media.Id);

        Assert.True(deleted);
        Assert.Null(await _repository.ReadAsync(media.Id));
    }

    // Counts the index rows directly: every search joins media_fts back to Media, so a leftover
    // index row for a deleted song would never show up in a search result.
    [Fact]
    public async Task DeleteAsync_AlsoClearsTheFtsIndex()
    {
        var media = await SeedAsync();
        Assert.Equal(1, await FtsRowsAsync(media.Id));

        await _repository.DeleteAsync(media.Id);

        Assert.Equal(0, await FtsRowsAsync(media.Id));
    }

    [Fact]
    public async Task DeleteAsync_ReturnsFalse_ForUnknownId()
    {
        Assert.False(await _repository.DeleteAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task DeleteAsync_Succeeds_WhenAPerformanceReferencesTheMedia()
    {
        var media = await SeedAsync();

        using (var context = await _factory.CreateDbContextAsync())
        {
            var user = new KHostUser { Id = Guid.NewGuid(), Name = "Singer" };
            context.Users.Add(user);
            context.Performances.Add(new Performance
            {
                Id = Guid.NewGuid(),
                SingerId = user.Id,
                MediaId = media.Id,
            });
            await context.SaveChangesAsync();
        }

        // Performances index MediaId but declare no foreign key, so this must not be blocked.
        Assert.True(await _repository.DeleteAsync(media.Id));
    }

    // A line's voiceover (AudioMediaId) has no foreign key, so the delete tidies those lines itself,
    // in the same save: a sound-only line goes, a line with a picture keeps it and loses the sound.
    [Fact]
    public async Task DeleteAsync_AVoiceover_RemovesSoundOnlyLinesAndClearsItOnPictureLines()
    {
        var still = await SeedAsync(MediaType.Image);
        var voice = await SeedAsync(MediaType.Audio);
        var otherVoice = await SeedAsync(MediaType.Audio);
        var poolId = await SeedPoolAsync(
            new MediaPoolEntry { MediaId = still.Id, AudioMediaId = voice.Id, AudioStart = TimeSpan.FromSeconds(3), Duration = TimeSpan.FromSeconds(9) },
            new MediaPoolEntry { AudioMediaId = voice.Id, AudioStart = TimeSpan.FromSeconds(1) },
            new MediaPoolEntry { MediaId = still.Id, AudioMediaId = otherVoice.Id, AudioStart = TimeSpan.FromSeconds(2) });

        Assert.True(await _repository.DeleteAsync(voice.Id));

        var lines = await LinesAsync(poolId);
        Assert.Equal(2, lines.Count);
        Assert.Equal(still.Id, lines[0].MediaId);
        Assert.Null(lines[0].AudioMediaId);
        Assert.Null(lines[0].AudioStart);
        Assert.Equal(TimeSpan.FromSeconds(9), lines[0].Duration);
        // A line using another voiceover is left alone.
        Assert.Equal(otherVoice.Id, lines[1].AudioMediaId);
        Assert.Equal(TimeSpan.FromSeconds(2), lines[1].AudioStart);
    }

    // Control: the picture's foreign key still takes its line, voiceover and all.
    [Fact]
    public async Task DeleteAsync_APicture_RemovesItsLine()
    {
        var still = await SeedAsync(MediaType.Image);
        var voice = await SeedAsync(MediaType.Audio);
        var poolId = await SeedPoolAsync(new MediaPoolEntry { MediaId = still.Id, AudioMediaId = voice.Id });

        Assert.True(await _repository.DeleteAsync(still.Id));

        Assert.Empty(await LinesAsync(poolId));
    }

    [Fact]
    public async Task IsInAnyPlaylistAsync_AnswersForAPictureOrAVoiceover()
    {
        var still = await SeedAsync(MediaType.Image);
        var voice = await SeedAsync(MediaType.Audio);
        var unused = await SeedAsync(MediaType.Audio);
        await SeedPoolAsync(new MediaPoolEntry { MediaId = still.Id, AudioMediaId = voice.Id });

        Assert.True(await _repository.IsInAnyPlaylistAsync(still.Id));
        Assert.True(await _repository.IsInAnyPlaylistAsync(voice.Id));
        Assert.False(await _repository.IsInAnyPlaylistAsync(unused.Id));
    }

    private async Task<Guid> SeedPoolAsync(params MediaPoolEntry[] entries)
    {
        var pool = new MediaPool { Id = Guid.NewGuid(), Name = $"Spots {Guid.NewGuid():N}", Purpose = PoolPurpose.Ads };
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i].Id = Guid.NewGuid();
            entries[i].Position = i;
            pool.Entries.Add(entries[i]);
        }

        using var context = await _factory.CreateDbContextAsync();
        context.MediaPools.Add(pool);
        await context.SaveChangesAsync();
        return pool.Id;
    }

    private async Task<long> FtsRowsAsync(Guid mediaId)
    {
        using var context = await _factory.CreateDbContextAsync();
        return await context.Database
            .SqlQuery<long>($"""SELECT COUNT(*) AS "Value" FROM "media_fts" WHERE "media_id" = {mediaId}""")
            .SingleAsync();
    }

    private async Task<List<MediaPoolEntry>> LinesAsync(Guid poolId)
    {
        using var context = await _factory.CreateDbContextAsync();
        return await context.MediaPoolEntries.Where(e => e.MediaPoolId == poolId).OrderBy(e => e.Position).ToListAsync();
    }

    private async Task<Media> SeedAsync(MediaType type = MediaType.Karaoke)
    {
        var media = new Media
        {
            Title = "Bohemian Rhapsody",
            Artist = "Queen",
            FilePath = $"/library/{Guid.NewGuid():N}.mp4",
            Format = "mp4",
            Status = MediaStatus.Ready,
            Type = type,
        };

        using var context = await _factory.CreateDbContextAsync();
        context.Media.Add(media);
        await context.SaveChangesAsync();

        return media;
    }
}
