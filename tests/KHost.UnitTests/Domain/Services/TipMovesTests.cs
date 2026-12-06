using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>"Moved up for a tip": the host moved a singer up and a tip for them was entered within two
/// minutes, in either order. The mark lasts until they sing that turn, leave, or the host clears it.</summary>
public class TipMovesTests : IDisposable
{
    // 9:40 pm the evening before, in the test zone (UTC-6, no summer time); the night ends at 4 am.
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-05T03:40:00Z");

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly List<KHostUser> _waiting = [];
    private readonly Guid _ben;
    private readonly Guid _dev;
    private readonly TipMoves _moves;

    public TipMovesTests()
    {
        _ben = Waiting("Ben");
        _dev = Waiting("Dev");
        _queue.Users.Returns(_ => _waiting.ToList());
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-6), "Test", "Test"));
        _moves = new TipMoves(_broker, _queue,
            new ShowNightClock(new TestOptionsMonitor<ShowNightClock.ServiceOptions>(new()), _time),
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), _time);
    }

    public void Dispose() => _moves.Dispose();

    private Guid Waiting(string name)
    {
        var user = new KHostUser { Id = Guid.NewGuid(), Name = name };
        _waiting.Add(user);
        return user.Id;
    }

    [Fact]
    public void MovedUpThenTipped_WithinTwoMinutes_IsMarked()
    {
        _moves.MovedUp(_ben, 3);
        _time.Advance(TimeSpan.FromSeconds(90));
        _moves.Tipped(_ben, 500);

        Assert.Equal(new TipMove(3, 500, Start.AddSeconds(90)), _moves.For(_ben));
    }

    [Fact]
    public void TippedThenMovedUp_WithinTwoMinutes_IsMarked()
    {
        _moves.Tipped(_ben, 2000);
        _time.Advance(TimeSpan.FromSeconds(30));
        _moves.MovedUp(_ben, 1);

        Assert.Equal(new TipMove(1, 2000, Start), _moves.For(_ben));
    }

    [Fact]
    public void ExactlyTwoMinutesApart_StillCounts()
    {
        _moves.MovedUp(_ben, 1);
        _time.Advance(TimeSpan.FromMinutes(2));
        _moves.Tipped(_ben, 500);

        Assert.NotNull(_moves.For(_ben));
    }

    [Fact]
    public void MoreThanTwoMinutesApart_EitherOrder_IsNotMarked()
    {
        _moves.MovedUp(_ben, 1);
        _time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        _moves.Tipped(_ben, 500);

        _moves.Tipped(_dev, 500);
        _time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        _moves.MovedUp(_dev, 1);

        Assert.Null(_moves.For(_ben));
        Assert.Null(_moves.For(_dev));
    }

    [Fact]
    public void AMoveAndATipForDifferentSingers_MarkNobody()
    {
        _moves.MovedUp(_ben, 2);
        _moves.Tipped(_dev, 500);

        Assert.Null(_moves.For(_ben));
        Assert.Null(_moves.For(_dev));
    }

    [Fact]
    public void AMoveOrATipAlone_MarksNobody()
    {
        _moves.MovedUp(_ben, 2);
        _moves.Tipped(_dev, 500);
        _time.Advance(TimeSpan.FromMinutes(10));

        Assert.Null(_moves.For(_ben));
        Assert.Null(_moves.For(_dev));
    }

    /// <summary>Three presses of ▲ are one move up three places.</summary>
    [Fact]
    public void SeveralStepsUp_AddUp()
    {
        _moves.MovedUp(_ben, 1);
        _time.Advance(TimeSpan.FromSeconds(5));
        _moves.MovedUp(_ben, 1);
        _time.Advance(TimeSpan.FromSeconds(5));
        _moves.Tipped(_ben, 500);
        _time.Advance(TimeSpan.FromSeconds(5));
        _moves.MovedUp(_ben, 1);

        Assert.Equal(3, _moves.For(_ben)!.Places);
    }

    [Fact]
    public void TwoTipsForOneMove_AddUp_AndTheTimeIsTheLatest()
    {
        _moves.Tipped(_ben, 500);
        _time.Advance(TimeSpan.FromSeconds(20));
        _moves.MovedUp(_ben, 2);
        _time.Advance(TimeSpan.FromSeconds(20));
        _moves.Tipped(_ben, 300);

        Assert.Equal(new TipMove(2, 800, Start.AddSeconds(40)), _moves.For(_ben));
    }

    [Fact]
    public void Cleared_TheMarkGoes_AndTheSameTipDoesNotBringItBack()
    {
        _moves.MovedUp(_ben, 1);
        _moves.Tipped(_ben, 500);

        _moves.Clear(_ben);
        _time.Advance(TimeSpan.FromSeconds(10));
        _moves.MovedUp(_ben, 1);

        Assert.Null(_moves.For(_ben));
    }

    [Fact]
    public void TheMark_StaysPastTheTwoMinutes()
    {
        _moves.MovedUp(_ben, 1);
        _moves.Tipped(_ben, 500);
        _time.Advance(TimeSpan.FromMinutes(40));
        _moves.Tidy();

        Assert.NotNull(_moves.For(_ben));
    }

    [Fact]
    public void StartingToSing_TakesTheMarkOff()
    {
        _moves.MovedUp(_ben, 1);
        _moves.Tipped(_ben, 500);
        _moves.MovedUp(_dev, 1);
        _moves.Tipped(_dev, 500);

        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ben });
        _playback.State.Returns(PlaybackState.Playing);
        _moves.Tidy();

        Assert.Null(_moves.For(_ben));
        Assert.NotNull(_moves.For(_dev));
    }

    /// <summary>Their song loaded but not started is not singing yet.</summary>
    [Fact]
    public void Loaded_ButNotPlaying_KeepsTheMark()
    {
        _moves.MovedUp(_ben, 1);
        _moves.Tipped(_ben, 500);

        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ben });
        _playback.State.Returns(PlaybackState.Paused);
        _moves.Tidy();

        Assert.NotNull(_moves.For(_ben));
    }

    /// <summary>A singer on the mic never gains a mark: their song has started (playing, paused mid-song
    /// or fading out), so a move and tip around it belong to no waiting turn.</summary>
    [Theory]
    [InlineData(PlaybackState.Playing)]
    [InlineData(PlaybackState.Paused)]
    [InlineData(PlaybackState.Stopping)]
    public void OnTheMic_AMoveAndATip_MarkNobody(PlaybackState state)
    {
        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ben });
        _playback.State.Returns(state);

        _moves.MovedUp(_ben, 2);
        _moves.Tipped(_ben, 500);
        _moves.MovedUp(_dev, 1);
        _moves.Tipped(_dev, 500);

        Assert.Null(_moves.For(_ben));
        Assert.NotNull(_moves.For(_dev));
    }

    /// <summary>A tip during the song still counts with a move up after it (their song ended, the
    /// host moves them up for the next round).</summary>
    [Fact]
    public void ATipMidSong_ThenAMoveUpAfterTheSong_IsMarked()
    {
        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ben });
        _playback.State.Returns(PlaybackState.Playing);
        _moves.Tipped(_ben, 500);

        _time.Advance(TimeSpan.FromSeconds(60));
        _playback.CurrentPerformance.Returns((Performance?)null);
        _playback.State.Returns(PlaybackState.Stopped);
        _moves.MovedUp(_ben, 3);

        Assert.Equal(new TipMove(3, 500, Start), _moves.For(_ben));
    }

    /// <summary>Tonight only: KHost left running, Ben still waiting and not sung since. Past the 4 am
    /// cut-off the mark is gone, read straight away or after a tidy.</summary>
    [Fact]
    public void TheMark_EndsWithTheNight()
    {
        _moves.MovedUp(_ben, 2);
        _moves.Tipped(_ben, 500);
        _time.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(20));   // 4 am

        Assert.Null(_moves.For(_ben));

        _moves.Tidy();
        Assert.Null(_moves.For(_ben));
    }

    [Fact]
    public void TheMark_StaysUntilTheCutOff()
    {
        _moves.MovedUp(_ben, 2);
        _moves.Tipped(_ben, 500);
        _time.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(19));   // 3:59 am
        _moves.Tidy();

        Assert.NotNull(_moves.For(_ben));
    }

    /// <summary>A move just before the cut-off and a tip just after it are on different nights.</summary>
    [Fact]
    public void AMoveAndATip_EitherSideOfTheCutOff_MarkNobody()
    {
        _time.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(19));   // 3:59 am
        _moves.MovedUp(_ben, 2);
        _time.Advance(TimeSpan.FromMinutes(1));                            // 4:00 am
        _moves.Tipped(_ben, 500);

        Assert.Null(_moves.For(_ben));
    }

    [Fact]
    public async Task TheNightEnding_IsAnnouncedOnTheNextTidy()
    {
        _moves.MovedUp(_ben, 2);
        _moves.Tipped(_ben, 500);
        var announced = 0;
        using var _ = _broker.Subscribe<TipMovesChanged>(_ => announced++);

        _time.Advance(TimeSpan.FromHours(20));
        await _broker.PublishAsync(new SingerQueueChanged());

        Assert.Equal(1, announced);
    }

    [Fact]
    public void LeavingTheQueue_TakesTheMarkOff()
    {
        _moves.MovedUp(_ben, 1);
        _moves.Tipped(_ben, 500);

        _waiting.RemoveAll(u => u.Id == _ben);
        _moves.Tidy();

        Assert.Null(_moves.For(_ben));
    }

    [Fact]
    public async Task TheBrokersMessages_DriveIt_AndEachMarkIsAnnounced()
    {
        var announced = 0;
        using var _ = _broker.Subscribe<TipMovesChanged>(_ => announced++);

        await _broker.PublishAsync(new SingerMovedUpByHost(_ben, 2));
        await _broker.PublishAsync(new TipEntered(_ben, 500));

        Assert.Equal(new TipMove(2, 500, Start), _moves.For(_ben));
        Assert.Equal(1, announced);

        _moves.Clear(_ben);
        Assert.Equal(2, announced);
    }

    [Fact]
    public async Task SingingStarts_OverTheBroker_TakesTheMarkOffAndAnnouncesIt()
    {
        _moves.MovedUp(_ben, 1);
        _moves.Tipped(_ben, 500);
        var announced = 0;
        using var _ = _broker.Subscribe<TipMovesChanged>(_ => announced++);

        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ben });
        _playback.State.Returns(PlaybackState.Playing);
        await _broker.PublishAsync(new PlaybackChanged());

        Assert.Null(_moves.For(_ben));
        Assert.Equal(1, announced);
    }
}
