using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>How long each singer with no songs has left before the venue's rule takes them out of the
/// queue: the same wait <see cref="IdleSingerRemover"/> keeps, read by the console.</summary>
public class IdleSingerCountdownTests : IDisposable
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IHostSelectedSinger _hostSelection = Substitute.For<IHostSelectedSinger>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IPinnedSingers _pins = Substitute.For<IPinnedSingers>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly List<Performance> _queued = [];
    private readonly List<KHostUser> _waiting = [];
    private readonly IdleSingerRemover _remover;
    private int _changes;
    private readonly IDisposable _counter;

    public IdleSingerCountdownTests()
    {
        _performances.ReadQueuedAsync().Returns(_ => _queued.ToList());
        _queue.Users.Returns(_ => _waiting.ToList());
        _queue.RemoveUserAsync(Arg.Any<Guid>()).Returns(call =>
        {
            _waiting.RemoveAll(u => u.Id == call.Arg<Guid>());
            return Task.CompletedTask;
        });
        Minutes(5);

        _remover = new IdleSingerRemover(
            NullLogger<IdleSingerRemover>.Instance, _broker, _venues, _queue, _hostSelection, _performances, _pins,
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), _time);
        _counter = _broker.Subscribe<IdleCountdownsChanged>(_ => Interlocked.Increment(ref _changes));
    }

    public void Dispose()
    {
        _counter.Dispose();
        _remover.Dispose();
    }

    private IIdleSingerCountdown Countdown => _remover;

    private void Minutes(int minutes)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { RemoveIdleSingersAfterMinutes = minutes },
        });

    private KHostUser Waiting(string name)
    {
        var user = new KHostUser { Id = Guid.NewGuid(), Name = name };
        _waiting.Add(user);
        return user;
    }

    private void Queued(KHostUser singer) => _queued.Add(new Performance { SingerId = singer.Id, MediaId = Guid.NewGuid() });

    private async Task At(TimeSpan after)
    {
        _time.Advance(after);
        await _remover.SweepAsync();
    }

    [Fact]
    public async Task ASingerWithNoSongs_CountsDownFromTheVenuesMinutes()
    {
        var ada = Waiting("Ada");

        await _remover.SweepAsync();
        Assert.Equal(TimeSpan.FromMinutes(5), Countdown.TimeLeft(ada.Id));

        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(TimeSpan.FromMinutes(3), Countdown.TimeLeft(ada.Id));
    }

    [Fact]
    public async Task JustBeforeTheTime_ReadsTheSecondsLeft()
    {
        var ada = Waiting("Ada");
        await _remover.SweepAsync();

        await At(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromSeconds(1), Countdown.TimeLeft(ada.Id));
    }

    [Fact]
    public async Task ASingerWithASong_IsNotCounting()
    {
        var ada = Waiting("Ada");
        Queued(ada);

        await _remover.SweepAsync();

        Assert.Null(Countdown.TimeLeft(ada.Id));
    }

    [Fact]
    public async Task PinnedOrSelectedSingers_AreNotCounting()
    {
        var ada = Waiting("Ada");
        var ben = Waiting("Ben");
        _pins.IsPinned(ada.Id).Returns(true);
        _hostSelection.HostSelectedUserId.Returns(ben.Id);

        await _remover.SweepAsync();

        Assert.Null(Countdown.TimeLeft(ada.Id));
        Assert.Null(Countdown.TimeLeft(ben.Id));
    }

    [Fact]
    public async Task WithRemovalOff_NobodyIsCounting()
    {
        var ada = Waiting("Ada");
        await _remover.SweepAsync();

        Minutes(0);
        await _remover.SweepAsync();

        Assert.Null(Countdown.TimeLeft(ada.Id));
    }

    [Fact]
    public async Task AddingASong_StopsTheCount_AndRunningOutAgainStartsItFromTheTop()
    {
        var ada = Waiting("Ada");
        await _remover.SweepAsync();
        await At(TimeSpan.FromMinutes(3));

        Queued(ada);
        await _remover.SweepAsync();
        Assert.Null(Countdown.TimeLeft(ada.Id));

        _queued.Clear();
        await At(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(5), Countdown.TimeLeft(ada.Id));
    }

    [Fact]
    public async Task ARemovedSinger_IsNotCounting()
    {
        var ada = Waiting("Ada");
        await _remover.SweepAsync();

        await At(TimeSpan.FromMinutes(5));

        Assert.Empty(_waiting);
        Assert.Null(Countdown.TimeLeft(ada.Id));
    }

    [Fact]
    public void ASingerNeverSeen_IsNotCounting()
        => Assert.Null(Countdown.TimeLeft(Guid.NewGuid()));

    /// <summary>The console redraws when someone starts or stops counting, not on every check.</summary>
    [Fact]
    public async Task StartingAndStoppingACount_SaysSo_ButACheckThatChangesNothingDoesNot()
    {
        var ada = Waiting("Ada");

        await _remover.SweepAsync();
        Assert.Equal(1, _changes);

        await At(TimeSpan.FromSeconds(10));
        Assert.Equal(1, _changes);

        Queued(ada);
        await _remover.SweepAsync();
        Assert.Equal(2, _changes);
    }
}
