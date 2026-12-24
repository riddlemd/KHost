using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.MediaPools;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.Domain.Services.MediaPools;

// Saves a playlist the way the manager pages do (PlaylistManager.SavePoolAsync: UpdateAsync with the
// entries attached, then ReplaceEntriesAsync) through the real service and repository on SQLite with
// no tracking, as the app runs, and reads every field back.
[Trait("Category", "Database")]
public class MediaPoolSaveRoundTripTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private readonly MediaPoolService _service;

    public MediaPoolSaveRoundTripTests()
    {
        var repository = new MediaPoolRepository(_database, NullLogger<BaseRepository<MediaPool>>.Instance);
        _service = new MediaPoolService(NullLogger<MediaPoolService>.Instance, repository,
            Substitute.For<IVenuesService>(), new MessageBroker(NullLogger<MessageBroker>.Instance));
    }

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<Media> SeedMediaAsync(string title, MediaType type, string format)
    {
        var media = new Media
        {
            Id = Guid.NewGuid(), FilePath = $"/m/{Guid.NewGuid():N}", Title = title, Artist = "",
            Format = format, Status = MediaStatus.Ready, Type = type,
        };
        await _database.SeedAsync(media);
        return media;
    }

    // Same body as PlaylistManager.SavePoolAsync.
    private async Task<bool> SaveLikeThePageAsync(MediaPool pool)
    {
        var existing = await _service.ReadAsync(pool.Id);
        if (existing is null)
            await _service.CreateAsync(pool);
        else
            await _service.UpdateAsync(pool);
        return await _service.ReplaceEntriesAsync(pool.Id, pool.Entries);
    }

    // What EditPlaylistDialog holds after reopening: copies of the stored lines, keeping their ids.
    private async Task<List<MediaPoolEntry>> ReopenAsync(Guid id)
        => [.. (await _service.ReadWithEntriesAsync(id))!.Entries.Select(e => new MediaPoolEntry
        {
            Id = e.Id, MediaPoolId = e.MediaPoolId, Position = e.Position, Weight = e.Weight,
            MediaId = e.MediaId, AudioMediaId = e.AudioMediaId, AudioStart = e.AudioStart,
            Duration = e.Duration, ChildPoolId = e.ChildPoolId,
        })];

    // The audit's repro, inverted: reopen, edit the trigger and an existing line, add a line with a
    // fresh id (as AddChosenEntry does). It threw DbUpdateConcurrencyException and saved nothing.
    [Fact]
    public async Task ExistingAdPlaylist_EditTriggerAndEntries_AddOne_RoundTrips()
    {
        var still = await SeedMediaAsync("Card", MediaType.Image, "PNG");
        var voice = await SeedMediaAsync("Voice", MediaType.Audio, "MP3");
        var video = await SeedMediaAsync("Clip", MediaType.Video, "MP4");
        var id = Guid.NewGuid();

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Spots", Purpose = PoolPurpose.Ads,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = still.Id }],
        }));

        var entries = await ReopenAsync(id);
        var firstId = entries[0].Id;
        entries[0].AudioMediaId = voice.Id;
        entries[0].AudioStart = TimeSpan.FromSeconds(2);
        entries[0].Duration = TimeSpan.FromSeconds(8);
        var addedId = Guid.NewGuid();
        entries.Add(new MediaPoolEntry { Id = addedId, MediaId = video.Id });

        var saved = await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Spots 2", Purpose = PoolPurpose.Ads, AdTrigger = AdTriggerMode.EveryNPerformances,
            AdTriggerInterval = 3, Entries = entries,
        });

        Assert.True(saved);
        var back = await _service.ReadWithEntriesAsync(id);
        Assert.Equal("Spots 2", back!.Name);
        Assert.Equal(AdTriggerMode.EveryNPerformances, back.AdTrigger);
        Assert.Equal(3, back.AdTriggerInterval);
        Assert.Equal(2, back.Entries.Count);
        Assert.Equal(voice.Id, back.Entries[0].AudioMediaId);
        Assert.Equal(TimeSpan.FromSeconds(2), back.Entries[0].AudioStart);
        Assert.Equal(TimeSpan.FromSeconds(8), back.Entries[0].Duration);
        Assert.Equal(video.Id, back.Entries[1].MediaId);
        Assert.Equal([firstId, addedId], back.Entries.Select(e => e.Id));
    }

    [Fact]
    public async Task ExistingBreakMusicPlaylist_AddATrack_RoundTrips()
    {
        var first = await SeedMediaAsync("First", MediaType.Audio, "MP3");
        var second = await SeedMediaAsync("Second", MediaType.Audio, "MP3");
        var id = Guid.NewGuid();

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Bed", Purpose = PoolPurpose.BreakMusic,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = first.Id }],
        }));

        var entries = await ReopenAsync(id);
        entries.Add(new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = second.Id });

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Bed", Purpose = PoolPurpose.BreakMusic, SelectionMode = PoolSelectionMode.Sequential,
            Entries = entries,
        }));

        var back = await _service.ReadWithEntriesAsync(id);
        Assert.Equal(PoolSelectionMode.Sequential, back!.SelectionMode);
        Assert.Equal([first.Id, second.Id], back.Entries.Select(e => e.MediaId));
    }

    // Everything the editor can do to the lines, in one save.
    [Fact]
    public async Task ExistingAdPlaylist_EditAddRemoveAndReorderInOneSave_RoundTrips()
    {
        var a = await SeedMediaAsync("A", MediaType.Image, "PNG");
        var b = await SeedMediaAsync("B", MediaType.Image, "PNG");
        var c = await SeedMediaAsync("C", MediaType.Image, "PNG");
        var d = await SeedMediaAsync("D", MediaType.Video, "MP4");
        var id = Guid.NewGuid();

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Spots", Purpose = PoolPurpose.Ads,
            Entries =
            [
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = a.Id },
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = b.Id },
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = c.Id },
            ],
        }));

        var entries = await ReopenAsync(id);
        var (lineA, lineC) = (entries[0], entries[2]);
        lineC.Duration = TimeSpan.FromSeconds(15);   // edit C
        lineA.Weight = 5;                             // edit A
        var lineD = new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = d.Id };

        // B removed, D added between, C moved to the top.
        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Spots", Purpose = PoolPurpose.Ads, Entries = [lineC, lineD, lineA],
        }));

        var back = (await _service.ReadWithEntriesAsync(id))!.Entries;
        Assert.Equal([c.Id, d.Id, a.Id], back.Select(e => e.MediaId));
        Assert.Equal([lineC.Id, lineD.Id, lineA.Id], back.Select(e => e.Id));
        Assert.Equal([0, 1, 2], back.Select(e => e.Position));
        Assert.Equal(TimeSpan.FromSeconds(15), back[0].Duration);
        Assert.Equal(5, back[2].Weight);
    }

    // A rename and a trigger change with the stored lines handed back unchanged.
    [Fact]
    public async Task ExistingAdPlaylist_RenameAndTriggerChangeWithEntriesAttached_RoundTrips()
    {
        var still = await SeedMediaAsync("Card", MediaType.Image, "PNG");
        var id = Guid.NewGuid();
        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Spots", Purpose = PoolPurpose.Ads,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = still.Id }],
        }));
        var entries = await ReopenAsync(id);

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Weekend spots", Purpose = PoolPurpose.Ads, SelectionMode = PoolSelectionMode.Weighted,
            NoRepeatCount = 1, AdTrigger = AdTriggerMode.EveryNMinutes, AdTriggerInterval = 20, Entries = entries,
        }));

        var back = await _service.ReadWithEntriesAsync(id);
        Assert.Equal("Weekend spots", back!.Name);
        Assert.Equal(PoolSelectionMode.Weighted, back.SelectionMode);
        Assert.Equal(1, back.NoRepeatCount);
        Assert.Equal(AdTriggerMode.EveryNMinutes, back.AdTrigger);
        Assert.Equal(20, back.AdTriggerInterval);
        Assert.Equal(entries[0].Id, Assert.Single(back.Entries).Id);

        // The search reads the folded name, which follows the rename.
        Assert.Single((await _service.SearchAsync("weekend", 1, 50, sort: null, options: null)).Items);
    }

    // A new playlist goes in with its lines attached to CreateAsync and then through
    // ReplaceEntriesAsync: the lines must be stored once, not twice.
    [Fact]
    public async Task NewPlaylist_CreatedWithEntriesAttached_StoresEachLineOnce()
    {
        var a = await SeedMediaAsync("A", MediaType.Image, "PNG");
        var b = await SeedMediaAsync("B", MediaType.Image, "PNG");
        var id = Guid.NewGuid();

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Spots", Purpose = PoolPurpose.Ads,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = a.Id }, new MediaPoolEntry { MediaId = b.Id }],
        }));

        using var context = _database.CreateDbContext();
        Assert.Equal(2, context.MediaPoolEntries.Count(e => e.MediaPoolId == id));
        Assert.Equal([a.Id, b.Id], (await _service.ReadWithEntriesAsync(id))!.Entries.Select(e => e.MediaId));
    }

    // The editor builds a new MediaPool and knows nothing of venue scoping (only a plugin sets
    // it), so a save must not turn a venue's own playlist into everyone's.
    [Fact]
    public async Task EditingAVenueScopedPlaylist_KeepsItsVenue()
    {
        var still = await SeedMediaAsync("Card", MediaType.Image, "PNG");
        var venueId = Guid.NewGuid();
        var id = Guid.NewGuid();
        await _service.CreateAsync(new MediaPool { Id = id, Name = "Bar spots", Purpose = PoolPurpose.Ads, VenueId = venueId });

        Assert.True(await SaveLikeThePageAsync(new MediaPool
        {
            Id = id, Name = "Bar spots", Purpose = PoolPurpose.Ads,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = still.Id }],
        }));

        Assert.Equal(venueId, (await _service.ReadAsync(id))!.VenueId);
    }
}
