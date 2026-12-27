using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Messaging;
using KHost.UnitTests.UserInterface;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Displays;

/// <summary>The card always names whoever is first: a reorder, a skip, a removal or a different
/// song under them changes it while it is up, and an empty queue takes it down.</summary>
public class NextSingerCardFollowsQueueTests : IDisposable
{
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly Dictionary<Guid, Media> _songs = [];
    private readonly List<Performance> _queued = [];
    private readonly NextSingerCardService _service;

    private readonly KHostUser _ada = new() { Id = Guid.NewGuid(), Name = "Ada" };
    private readonly KHostUser _ben = new() { Id = Guid.NewGuid(), Name = "Ben" };

    private readonly List<NextSingerCard> _announced = [];
    private int _withdrawn;
    private readonly IDisposable _probes;

    public NextSingerCardFollowsQueueTests()
    {
        _venues.ReadSelectedVenueAsync().Returns(_ => new Venue { Name = "Bar", Settings = new() });
        _queue.Users.Returns(_ => [_ada, _ben]);
        _performances.ReadQueuedAsync().Returns(_ => [.. _queued]);
        _media.ReadsMany(_songs.GetValueOrDefault);
        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());

        var upNext = new UpNextService(NullLogger<UpNextService>.Instance, _broker, _venues, _queue, _performances, _media,
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), TimeProvider.System);
        _service = new(NullLogger<NextSingerCardService>.Instance, _broker, upNext, _playback);

        var announced = _broker.Subscribe<NextSingerAnnounced>(m => { lock (_announced) _announced.Add(m.Card); });
        var withdrawn = _broker.Subscribe<NextSingerWithdrawn>(_ => Interlocked.Increment(ref _withdrawn));
        _probes = new CompositeDisposable(announced, withdrawn);
    }

    public void Dispose()
    {
        _probes.Dispose();
        _service.Dispose();
    }

    /// <summary>The list may have moved: what UpNextService says once per host action.</summary>
    private async Task UpNextMovedAsync()
    {
        _broker.Announce(new UpNextChanged());
        await _service.FollowingAsync();
    }

    private void Queued(KHostUser singer, string title)
    {
        var mediaId = Guid.NewGuid();
        _songs[mediaId] = new Media { Id = mediaId, Title = title, FilePath = "/x.mp4" };
        _queued.Add(new Performance { SingerId = singer.Id, MediaId = mediaId });
    }

    [Fact]
    public async Task AReorder_ChangesTheCardToTheNewFirstSinger()
    {
        await _service.AnnounceAsync();

        _queue.Users.Returns(_ => [_ben, _ada]);
        await UpNextMovedAsync();

        Assert.Equal(["Ada", "Ben"], _announced.Select(c => c.Singer));
        Assert.True(_service.IsAnnounced);
        Assert.Equal(0, _withdrawn);
    }

    [Fact]
    public async Task TheFirstSingersRemoval_NamesWhoeverIsFirstNow()
    {
        await _service.AnnounceAsync();

        _queue.Users.Returns(_ => [_ben]);
        await UpNextMovedAsync();

        Assert.Equal("Ben", _announced[^1].Singer);
    }

    [Fact]
    public async Task ADifferentSongForTheSameSinger_ChangesTheCard()
    {
        Queued(_ada, "Africa");
        await _service.AnnounceAsync();

        _queued.Clear();
        Queued(_ada, "Rosanna");
        await UpNextMovedAsync();

        Assert.Equal(["Africa", "Rosanna"], _announced.Select(c => c.Song));
    }

    /// <summary>Nothing moved for the card (another singer's song, a late duplicate): the screen is
    /// not sent the same card again.</summary>
    [Fact]
    public async Task AChangeThatLeavesTheCardTheSame_SendsNothing()
    {
        await _service.AnnounceAsync();

        Queued(_ben, "Hold the Line");
        await UpNextMovedAsync();

        Assert.Single(_announced);
    }

    [Fact]
    public async Task AnEmptyQueue_TakesTheCardDown()
    {
        await _service.AnnounceAsync();

        _queue.Users.Returns(_ => []);
        await UpNextMovedAsync();

        Assert.False(_service.IsAnnounced);
        Assert.Equal(1, _withdrawn);
    }

    [Fact]
    public async Task WithNoCardUp_TheQueueMovingPutsNothingUp()
    {
        _queue.Users.Returns(_ => [_ben, _ada]);
        await UpNextMovedAsync();

        Assert.Empty(_announced);
        Assert.False(_service.IsAnnounced);
    }

    /// <summary>The host took the card down while it was being rebuilt: it stays down.</summary>
    [Fact]
    public async Task AWithdrawalDuringTheRebuild_KeepsTheCardDown()
    {
        await _service.AnnounceAsync();
        var gate = new TaskCompletionSource();
        _queue.Users.Returns(_ => [_ben, _ada]);
        _venues.ReadSelectedVenueAsync().Returns<Task<Venue?>>(async _ =>
        {
            await gate.Task;
            return new Venue { Name = "Bar", Settings = new() };
        });

        _broker.Announce(new UpNextChanged());
        await _service.WithdrawAsync();
        gate.SetResult();
        await _service.FollowingAsync();

        Assert.Single(_announced);
        Assert.False(_service.IsAnnounced);
        Assert.Equal(1, _withdrawn);
    }

    [Fact]
    public async Task AFailedRebuild_LeavesTheCardAsItWas()
    {
        await _service.AnnounceAsync();
        _venues.ReadSelectedVenueAsync().Returns<Task<Venue?>>(_ => throw new InvalidOperationException("db"));

        await UpNextMovedAsync();

        Assert.True(_service.IsAnnounced);
        Assert.Single(_announced);
    }

    private sealed class CompositeDisposable(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items) item.Dispose();
        }
    }
}
