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

/// <summary>The idle-singer rule against the real queue (FIFO): who counts as selected after a song.
/// Playback is a substitute driven in the order PlaybackService.LoadAsync, PlayAsync and
/// ConcludeAsync/EndedAsync set its state and call the queue.</summary>
public sealed class IdleSingerRemoverQueueTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-05T03:00:00Z");

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IUsersRepository _users = Substitute.For<IUsersRepository>();
    private readonly IPerformancesRepository _performancesRepository = Substitute.For<IPerformancesRepository>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IShowNightClock _showNight = Substitute.For<IShowNightClock>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly Dictionary<Guid, KHostUser> _userDb = [];
    private readonly HashSet<Guid> _hasSongs = [];
    private readonly SingerQueueService _queue;
    private readonly IServiceProvider _services;
    private IdleSingerRemover? _remover;
    private Performance? _current;

    public IdleSingerRemoverQueueTests()
    {
        _users.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(args => Task.FromResult(((IEnumerable<Guid>)args[0]).Where(_userDb.ContainsKey).Select(id => _userDb[id]).ToList()));
        _performancesRepository.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new Dictionary<Guid, DateTime>());
        _performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(new Dictionary<Guid, int>());
        _performances.ReadQueuedAsync().Returns(_ => _hasSongs.Select(id => new Performance { SingerId = id, MediaId = Guid.NewGuid() }).ToList());
        _playback.CurrentPerformance.Returns(_ => _current);
        Minutes(10);

        _queue = new SingerQueueService(NullLogger<SingerQueueService>.Instance, _cache, _performances, _users,
            _performancesRepository, _venues, Substitute.For<IAnalyticsService>(),
            new QueueRotationStrategyFactory([new FifoStrategy()]), _showNight, _broker);
        _services = new ServiceCollection().AddSingleton(_playback).BuildServiceProvider();
    }

    public void Dispose()
    {
        _remover?.Dispose();
        _queue.Dispose();
    }

    // No QueueRotation in the settings: the queue falls back to classic FIFO, drop to the end.
    private void Minutes(int minutes)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { RemoveIdleSingersAfterMinutes = minutes },
        });

    private IdleSingerRemover Remover() => _remover ??= new IdleSingerRemover(NullLogger<IdleSingerRemover>.Instance,
        _broker, _venues, _queue, _queue, _performances, new PinnedSingers(_broker, _queue), _services, _time);

    private async Task<Guid> JoinAsync(string name, bool songs)
    {
        var user = new KHostUser { Id = Guid.NewGuid(), Name = name };
        _userDb[user.Id] = user;
        if (songs) _hasSongs.Add(user.Id);
        await _queue.AddUserAsync(user.Id);
        return user.Id;
    }

    // PlaybackService.LoadAsync: CurrentPerformance set, then the queue move and lock, then PlaybackChanged.
    private async Task LoadAsync(Guid singer)
    {
        _current = new Performance { SingerId = singer, MediaId = Guid.NewGuid() };
        await _queue.MoveUserToStartAsync(singer);
        _queue.LockTopSlot();
        await _broker.PublishAsync(new PlaybackChanged());
    }

    // EndedAsync: performance cleared, unlock, rotate (which selects the new first singer), then PlaybackChanged.
    private async Task EndAsync()
    {
        var singer = _current!.SingerId;
        _current = null;
        _queue.UnlockTopSlot();
        await _queue.RotateQueueAsync(singer);
        await _broker.PublishAsync(new PlaybackChanged());
    }

    // In 10-second steps, so the remover's own clock ticks as it would.
    private void Pass(TimeSpan span)
    {
        for (var passed = TimeSpan.Zero; passed < span; passed += TimeSpan.FromSeconds(10))
            _time.Advance(TimeSpan.FromSeconds(10));
    }

    private List<Guid> Order => [.. _queue.Users.Select(u => u.Id)];

    /// <summary>One turn with a singer with no songs on top: "Play next" is for the top singer and
    /// greyed out for her, so the host clicks the next singer with songs, waits a minute, plays, and
    /// the song runs four minutes.</summary>
    private async Task TurnAsync()
    {
        var next = Order.First(_hasSongs.Contains);
        await _queue.SelectUserAsync(next);
        Pass(TimeSpan.FromMinutes(1));
        await LoadAsync(next);
        Pass(TimeSpan.FromMinutes(4));
        await EndAsync();
    }

    /// <summary>The queue picks the first singer after every song. That pick is not the host
    /// choosing her, so a singer with no songs who sits on top is still removed once the venue's
    /// minutes have passed.</summary>
    [Fact]
    public async Task ASingerTheQueuePicksAfterASong_IsStillRemoved()
    {
        Remover();
        var amy = await JoinAsync("Amy", songs: false);
        await JoinAsync("Ben", songs: true);
        await JoinAsync("Carl", songs: true);

        await TurnAsync();
        Assert.Equal(amy, _queue.SelectedUserId);   // the queue picked her

        for (var song = 0; song < 3 && Order.Contains(amy); song++)
            await TurnAsync();

        Assert.DoesNotContain(amy, Order);
    }

    /// <summary>The host clicking the singer the queue already picked makes the pick theirs.</summary>
    [Fact]
    public async Task ASingerTheHostClicksAfterTheQueuePickedThem_IsSpared()
    {
        Remover();
        var amy = await JoinAsync("Amy", songs: false);
        await JoinAsync("Ben", songs: true);
        await TurnAsync();
        Assert.Equal(amy, _queue.SelectedUserId);

        await _queue.SelectUserAsync(amy);
        Pass(TimeSpan.FromHours(1));

        Assert.Contains(amy, Order);
    }

    /// <summary>Control: a singer the host selects is spared however long the host takes.</summary>
    [Fact]
    public async Task ASingerTheHostSelects_IsSpared()
    {
        Remover();
        await JoinAsync("Ben", songs: true);
        var amy = await JoinAsync("Amy", songs: false);

        await _queue.SelectUserAsync(amy);
        Pass(TimeSpan.FromHours(1));

        Assert.Contains(amy, Order);
    }
}
