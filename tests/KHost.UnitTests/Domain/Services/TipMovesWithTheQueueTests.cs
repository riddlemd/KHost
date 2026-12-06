using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.QueueRotation;
using KHost.Domain.Services.QueueRotation.Modes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The real queue (FIFO) and the real <see cref="TipMoves"/> on one broker. Playback is a
/// substitute driven in the order PlaybackService.LoadAsync, PlayAsync and ConcludeAsync set its state
/// and call the queue.</summary>
public sealed class TipMovesWithTheQueueTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-05T03:00:00Z");

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IUsersRepository _users = Substitute.For<IUsersRepository>();
    private readonly IPerformancesRepository _performancesRepository = Substitute.For<IPerformancesRepository>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly Dictionary<Guid, KHostUser> _userDb = [];
    private readonly SingerQueueService _queue;
    private readonly TipMoves _tipMoves;
    private PlaybackState _state = PlaybackState.Stopped;
    private Performance? _current;

    public TipMovesWithTheQueueTests()
    {
        _users.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(args => Task.FromResult(((IEnumerable<Guid>)args[0]).Where(_userDb.ContainsKey).Select(id => _userDb[id]).ToList()));
        _performancesRepository.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new Dictionary<Guid, DateTime>());
        _performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(new Dictionary<Guid, int>());
        _performances.ReadQueuedAsync().Returns(_ => _userDb.Keys.Select(id => new Performance { SingerId = id, MediaId = Guid.NewGuid() }).ToList());
        _playback.State.Returns(_ => _state);
        _playback.CurrentPerformance.Returns(_ => _current);

        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar" });

        _queue = new SingerQueueService(NullLogger<SingerQueueService>.Instance, Substitute.For<ICacheService>(), _performances,
            _users, _performancesRepository, venues, Substitute.For<IAnalyticsService>(),
            new QueueRotationStrategyFactory([new FifoStrategy()]), Substitute.For<IShowNightClock>(), _broker);
        _tipMoves = new TipMoves(_broker, _queue,
            new ShowNightClock(new TestOptionsMonitor<ShowNightClock.ServiceOptions>(new()), _time),
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), _time);
    }

    public void Dispose()
    {
        _tipMoves.Dispose();
        _queue.Dispose();
    }

    private async Task<Guid> JoinAsync(string name)
    {
        var user = new KHostUser { Id = Guid.NewGuid(), Name = name };
        _userDb[user.Id] = user;
        await _queue.AddUserAsync(user.Id);
        return user.Id;
    }

    // LoadAsync: ResetState (Stopped), CurrentPerformance set, then the queue move and lock, then PlaybackChanged.
    private async Task LoadAsync(Guid singer)
    {
        _state = PlaybackState.Stopped;
        _current = new Performance { SingerId = singer, MediaId = Guid.NewGuid() };
        await _queue.MoveUserToStartAsync(singer);
        _queue.LockTopSlot();
        await _broker.PublishAsync(new PlaybackChanged());
    }

    private async Task PlayAsync()
    {
        _state = PlaybackState.Playing;
        await _broker.PublishAsync(new PlaybackChanged());
    }

    // ConcludeAsync: ResetState (Stopped), then EndedAsync (performance cleared, unlock, rotate), then PlaybackChanged.
    private async Task EndAsync()
    {
        var singer = _current!.SingerId;
        _state = PlaybackState.Stopped;
        _current = null;
        _queue.UnlockTopSlot();
        await _queue.RotateQueueAsync(singer);
        await _broker.PublishAsync(new PlaybackChanged());
    }

    private List<Guid> Order => [.. _queue.Users.Select(u => u.Id)];

    /// <summary>Ben is played out of turn from 3rd (the load announces a move up), and a tip for him is
    /// entered a minute into his song with nothing else touching the queue. He is on the mic, so no coin:
    /// before, the mark was made mid-song and sat on his row for the whole next rotation.</summary>
    [Fact]
    public async Task ATipMidSong_AfterAnOutOfTurnLoad_LeavesNoMark()
    {
        var amy = await JoinAsync("Amy");
        await JoinAsync("Carl");
        var ben = await JoinAsync("Ben");

        await LoadAsync(ben);
        await PlayAsync();
        _time.Advance(TimeSpan.FromSeconds(60));
        await _broker.PublishAsync(new TipEntered(ben, 500));
        Assert.Null(_tipMoves.For(ben));

        _time.Advance(TimeSpan.FromMinutes(3));
        await EndAsync();
        Assert.Equal(ben, Order[^1]);

        await LoadAsync(amy);
        await PlayAsync();
        Assert.Null(_tipMoves.For(ben));
    }
}
