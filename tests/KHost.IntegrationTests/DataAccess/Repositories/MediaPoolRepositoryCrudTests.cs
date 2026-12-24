using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a playlist with every column filled and lines that fill
/// every column of theirs (a picture, a nested playlist, a voiceover with its start and length),
/// against a migrated database. Each write is read back through a new context; each update and
/// delete starts from a playlist read earlier, as the editor holds one.</summary>
[Trait("Category", "Database")]
public class MediaPoolRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-pools-crud");
    private readonly MediaPoolRepository _repository;
    private readonly MediaRepository _media;

    public MediaPoolRepositoryCrudTests()
    {
        _repository = new MediaPoolRepository(_database, NullLogger<BaseRepository<MediaPool>>.Instance);
        _media = new MediaRepository(_database, NullLogger<BaseRepository<Media>>.Instance);
    }

    public void Dispose() => _database.Dispose();

    private async Task<(Media Picture, Media Voice, MediaPool Child)> SeedTargetsAsync()
    {
        var picture = await _media.CreateAsync(FullyFilled.Fill(new Media { FilePath = "", Title = "" }, seed: 5));
        var voice = await _media.CreateAsync(FullyFilled.Fill(new Media { FilePath = "", Title = "" }, seed: 6));
        var child = await _repository.CreateAsync(new MediaPool { Name = "Inside" });
        return (picture, voice, child);
    }

    private static MediaPool NewPool(int seed = 1) => FullyFilled.Fill(new MediaPool { Name = "" }, seed);

    private static List<MediaPoolEntry> NewEntries(int seed, (Media Picture, Media Voice, MediaPool Child) targets)
        => [.. Enumerable.Range(0, 2).Select(i =>
        {
            var entry = FullyFilled.Fill(new MediaPoolEntry(), seed * 10 + i);
            entry.MediaPoolId = Guid.Empty;
            entry.Position = i;
            entry.MediaId = targets.Picture.Id;
            entry.AudioMediaId = targets.Voice.Id;
            entry.ChildPoolId = targets.Child.Id;
            return entry;
        })];

    private static void AssertSameEntries(IReadOnlyList<MediaPoolEntry> expected, MediaPool read)
    {
        Assert.Equal(expected.Count, read.Entries.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(read.Id, read.Entries[i].MediaPoolId);
            Assert.Equal(i, read.Entries[i].Position);
            FullyFilled.AssertSame(expected[i], read.Entries[i], "MediaPoolEntry.MediaPoolId", "MediaPoolEntry.Position");
        }
    }

    [Fact]
    public async Task CreateAsync_AFullyFilledPlaylistWithItsLines_ReadsBackEveryColumn()
    {
        var targets = await SeedTargetsAsync();
        var pool = NewPool();
        pool.Entries = NewEntries(1, targets);

        await _repository.CreateAsync(pool);

        var read = (await _repository.ReadWithEntriesAsync(pool.Id))!;
        FullyFilled.AssertSame(pool, read);
        AssertSameEntries(pool.Entries, read);
    }

    /// <summary>The playlist row alone: its lines are <c>ReplaceEntriesAsync</c>'s, and its venue
    /// stays as stored, since the editor builds a pool that knows nothing of it.</summary>
    [Fact]
    public async Task UpdateAsync_AFullyFilledPlaylistReadEarlier_SavesEveryColumnButItsVenue()
    {
        var targets = await SeedTargetsAsync();
        var pool = NewPool();
        pool.Entries = NewEntries(1, targets);
        await _repository.CreateAsync(pool);
        var edited = FullyFilled.Fill((await _repository.ReadWithEntriesAsync(pool.Id))!, seed: 2);

        await _repository.UpdateAsync(edited);

        var read = (await _repository.ReadWithEntriesAsync(pool.Id))!;
        FullyFilled.AssertSame(edited, read, "MediaPool.VenueId");
        Assert.Equal(pool.VenueId, read.VenueId);
        AssertSameEntries(pool.Entries, read);
    }

    [Fact]
    public async Task ReplaceEntriesAsync_FullyFilledLinesOnAPlaylistReadEarlier_SavesEveryColumnOfEach()
    {
        var targets = await SeedTargetsAsync();
        var pool = NewPool();
        pool.Entries = NewEntries(1, targets);
        await _repository.CreateAsync(pool);
        var read = (await _repository.ReadWithEntriesAsync(pool.Id))!;
        var lines = NewEntries(2, targets);

        await _repository.ReplaceEntriesAsync(read.Id, lines);

        var after = (await _repository.ReadWithEntriesAsync(pool.Id))!;
        AssertSameEntries(lines, after);
        FullyFilled.AssertSame(pool, after);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledPlaylistReadEarlier_TakesItsLinesAndLeavesWhatTheyNamed()
    {
        var targets = await SeedTargetsAsync();
        var pool = NewPool();
        pool.Entries = NewEntries(1, targets);
        await _repository.CreateAsync(pool);
        var read = (await _repository.ReadWithEntriesAsync(pool.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(pool.Id));
        using var context = _database.CreateDbContext();
        Assert.False(await context.MediaPoolEntries.AnyAsync(e => e.MediaPoolId == pool.Id));
        Assert.NotNull(await _repository.ReadAsync(targets.Child.Id));
        Assert.NotNull(await _media.ReadAsync(targets.Picture.Id));
        Assert.NotNull(await _media.ReadAsync(targets.Voice.Id));
    }
}
