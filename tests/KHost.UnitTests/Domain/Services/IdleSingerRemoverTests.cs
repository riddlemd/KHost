using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The venue's "remove singers with no songs after" rule: who it takes out of the queue, and when.</summary>
public class IdleSingerRemoverTests : IDisposable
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
    private IdleSingerRemover? _remover;

    public IdleSingerRemoverTests()
    {
        _performances.ReadQueuedAsync().Returns(_ => _queued.ToList());
        _queue.Users.Returns(_ => _waiting.ToList());
        _queue.RemoveUserAsync(Arg.Any<Guid>()).Returns(call =>
        {
            _waiting.RemoveAll(u => u.Id == call.Arg<Guid>());
            return Task.CompletedTask;
        });
        Minutes(5);
    }

    public void Dispose() => _remover?.Dispose();

    private IdleSingerRemover Remover()
        => _remover ??= new IdleSingerRemover(
            NullLogger<IdleSingerRemover>.Instance, _broker, _venues, _queue, _hostSelection, _performances, _pins,
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), _time);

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

    private Performance Queued(KHostUser singer)
    {
        var performance = new Performance { SingerId = singer.Id, MediaId = Guid.NewGuid() };
        _queued.Add(performance);
        return performance;
    }

    private async Task At(TimeSpan after)
    {
        _time.Advance(after);
        await Remover().SweepAsync();
    }

    [Fact]
    public async Task ASingerWithNoSongs_IsRemoved_OnceTheVenuesMinutesHavePassed()
    {
        var ada = Waiting("Ada");

        await Remover().SweepAsync();
        await At(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());

        await At(TimeSpan.FromSeconds(1));
        await _queue.Received(1).RemoveUserAsync(ada.Id);
    }

    [Fact]
    public async Task Off_RemovesNobody()
    {
        Minutes(0);
        Waiting("Ada");

        await Remover().SweepAsync();
        await At(TimeSpan.FromHours(2));

        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task ASingerWithASongQueued_IsNeverRemoved()
    {
        var ada = Waiting("Ada");
        Queued(ada);

        await Remover().SweepAsync();
        await At(TimeSpan.FromHours(1));

        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());
    }

    /// <summary>The wait counts from when they last ran out, not from when they first did.</summary>
    [Fact]
    public async Task AddingASong_StartsTheWaitAgain()
    {
        var ada = Waiting("Ada");

        await Remover().SweepAsync();
        var song = Queued(ada);
        await At(TimeSpan.FromMinutes(4));
        _queued.Remove(song);
        await At(TimeSpan.FromMinutes(4));
        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());

        // Ran out again at 8 minutes, so the five minutes count from there.
        await At(TimeSpan.FromMinutes(5));
        await _queue.Received(1).RemoveUserAsync(ada.Id);
    }

    /// <summary>Their last song is playing, so it no longer counts as queued; they're still on the mic.</summary>
    [Fact]
    public async Task TheSingerOnTheMic_IsNeverRemoved()
    {
        var ada = Waiting("Ada");
        _playback.CurrentPerformance.Returns(new Performance { SingerId = ada.Id, MediaId = Guid.NewGuid() });

        await Remover().SweepAsync();
        await At(TimeSpan.FromHours(1));

        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());
    }

    /// <summary>A host with a singer selected may be picking their song; the wait counts from when
    /// the host moved on, not from before.</summary>
    [Fact]
    public async Task APinnedSinger_IsNeverRemoved_AndTheirWaitStartsOnceUnpinned()
    {
        var ada = Waiting("Ada");
        var ben = Waiting("Ben");
        _pins.IsPinned(ada.Id).Returns(true);

        await Remover().SweepAsync();
        await At(TimeSpan.FromHours(1));
        await _queue.DidNotReceive().RemoveUserAsync(ada.Id);
        await _queue.Received(1).RemoveUserAsync(ben.Id);

        _pins.IsPinned(ada.Id).Returns(false);
        await At(TimeSpan.Zero);
        await At(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await _queue.DidNotReceive().RemoveUserAsync(ada.Id);

        await At(TimeSpan.FromSeconds(1));
        await _queue.Received(1).RemoveUserAsync(ada.Id);
    }

    [Fact]
    public async Task TheSelectedSinger_IsNeverRemoved_AndTheirWaitStartsOnceDeselected()
    {
        var ada = Waiting("Ada");
        _hostSelection.HostSelectedUserId.Returns(ada.Id);

        await Remover().SweepAsync();
        await At(TimeSpan.FromHours(1));
        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());

        _hostSelection.HostSelectedUserId.Returns((Guid?)null);
        await At(TimeSpan.Zero);
        await At(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await _queue.DidNotReceive().RemoveUserAsync(Arg.Any<Guid>());

        await At(TimeSpan.FromSeconds(1));
        await _queue.Received(1).RemoveUserAsync(ada.Id);
    }

    [Fact]
    public async Task OnlyTheSingersWithNoSongs_AreRemoved()
    {
        var ada = Waiting("Ada");
        var bo = Waiting("Bo");
        Queued(bo);

        await Remover().SweepAsync();
        await At(TimeSpan.FromMinutes(5));

        await _queue.Received(1).RemoveUserAsync(ada.Id);
        await _queue.DidNotReceive().RemoveUserAsync(bo.Id);
    }

    /// <summary>Nobody has to look: the remover checks on its own as time passes.</summary>
    [Fact]
    public async Task TheClock_RemovesThemWithoutBeingAsked()
    {
        var ada = Waiting("Ada");
        Remover();

        for (var i = 0; i < 40 && _waiting.Count > 0; i++)
        {
            _time.Advance(IdleSingerRemover.CheckEvery);
            await Task.Delay(5);
        }

        await _queue.Received(1).RemoveUserAsync(ada.Id);
    }
}
