using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.MediaPools;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.Domain.Services.MediaPools;

// Deleting playlists through the real service and repository on SQLite.
[Trait("Category", "Database")]
public class MediaPoolDeleteTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly MediaPoolService _service;

    public MediaPoolDeleteTests()
    {
        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(Task.FromResult(new PaginatedResult<Venue> { Items = [] }));
        var repository = new MediaPoolRepository(_database, NullLogger<BaseRepository<MediaPool>>.Instance);
        _service = new MediaPoolService(NullLogger<MediaPoolService>.Instance, repository, _venues,
            new MessageBroker(NullLogger<MessageBroker>.Instance));
    }

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<Guid> SaveAsync(string name, params MediaPoolEntry[] entries)
    {
        var id = Guid.NewGuid();
        await _service.CreateAsync(new MediaPool { Id = id, Name = name, Purpose = PoolPurpose.Ads });
        Assert.True(await _service.ReplaceEntriesAsync(id, entries));
        return id;
    }

    private async Task<Guid> StillAsync()
    {
        var media = new Media
        {
            Id = Guid.NewGuid(), FilePath = $"/m/{Guid.NewGuid():N}", Title = "Card", Artist = "",
            Format = "PNG", Status = MediaStatus.Ready, Type = MediaType.Image,
        };
        await _database.SeedAsync(media);
        return media.Id;
    }

    // The foreign key refused it as a raw DbUpdateException, which the console showed as "KHost
    // hit a problem it did not expect". It is a refusal the host can act on: say which playlist.
    [Fact]
    public async Task DeleteAsync_APlaylistAnotherContains_IsRefusedNamingThatPlaylist()
    {
        var child = await SaveAsync("Drinks", new MediaPoolEntry { MediaId = await StillAsync() });
        await SaveAsync("All spots", new MediaPoolEntry { ChildPoolId = child });

        var refused = await Assert.ThrowsAsync<KHostException>(() => _service.DeleteAsync(child));

        Assert.Equal("KH-PLAYLIST-IN-USE", refused.ReferenceCode);
        Assert.Contains("“Drinks”", refused.WhatHappened);
        Assert.Contains("“All spots”", refused.WhatHappened);
        Assert.NotNull(await _service.ReadAsync(child));
        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
    }

    [Fact]
    public async Task DeleteAsync_APlaylistSeveralContain_NamesEachOfThem()
    {
        var child = await SaveAsync("Drinks", new MediaPoolEntry { MediaId = await StillAsync() });
        await SaveAsync("Friday", new MediaPoolEntry { ChildPoolId = child });
        await SaveAsync("Saturday", new MediaPoolEntry { ChildPoolId = child });

        var refused = await Assert.ThrowsAsync<KHostException>(() => _service.DeleteAsync(child));

        Assert.Contains("“Friday”", refused.WhatHappened);
        Assert.Contains("“Saturday”", refused.WhatHappened);
    }

    // Control: once taken out of the playlist that held it, it deletes.
    [Fact]
    public async Task DeleteAsync_APlaylistNoOtherContains_Deletes()
    {
        var child = await SaveAsync("Drinks", new MediaPoolEntry { MediaId = await StillAsync() });
        var parent = await SaveAsync("All spots", new MediaPoolEntry { ChildPoolId = child });
        Assert.True(await _service.ReplaceEntriesAsync(parent, []));

        Assert.True(await _service.DeleteAsync(child));

        Assert.Null(await _service.ReadAsync(child));
    }

    // A playlist that contains others is not held by them: deleting it takes only its own lines.
    [Fact]
    public async Task DeleteAsync_APlaylistThatContainsAnother_Deletes()
    {
        var child = await SaveAsync("Drinks", new MediaPoolEntry { MediaId = await StillAsync() });
        var parent = await SaveAsync("All spots", new MediaPoolEntry { ChildPoolId = child });

        Assert.True(await _service.DeleteAsync(parent));

        Assert.NotNull(await _service.ReadAsync(child));
    }
}
