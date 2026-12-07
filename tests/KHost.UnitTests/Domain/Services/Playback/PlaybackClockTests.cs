using KHost.Abstractions.Services;
using KHost.Domain.Services.Playback;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.Playback;

public class PlaybackClockTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero));
    private TimeSpan _displayStartTimeout = TimeSpan.Zero;
    private double _rate = 1.0;
    private readonly PlaybackClock _clock;

    public PlaybackClockTests()
    {
        _clock = new PlaybackClock(
            _time,
            NullLogger.Instance,
            () => _displayStartTimeout,
            () => _rate,
            () => Task.CompletedTask);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private DisplayPlaybackStatus Report(TimeSpan position, DateTime sampledAtUtc)
        => new() { Position = position, IsPlaying = true, SampledAtUtc = sampledAtUtc };

    private long LiveGeneration()
    {
        _clock.Start();
        Assert.True(_clock.TryAdvance(out var generation));
        return generation;
    }

    [Fact]
    public void AClaim_MovesTheGenerationOn()
    {
        var claimed = LiveGeneration();

        Assert.True(_clock.TryClaim(claimed));

        Assert.True(_clock.TryAdvance(out var after));
        Assert.NotEqual(claimed, after);
    }

    [Fact]
    public void AClaimedSong_CannotBeClaimedAgain_UnderAGenerationReadBeforeItsReset()
    {
        Assert.True(_clock.TryClaim(LiveGeneration()));

        Assert.True(_clock.TryAdvance(out var readWhileConcluding));

        Assert.False(_clock.TryClaim(readWhileConcluding));
    }

    [Fact]
    public void Reset_LetsTheNextSongBeClaimed()
    {
        Assert.True(_clock.TryClaim(LiveGeneration()));

        _clock.Reset();

        Assert.True(_clock.TryClaim(LiveGeneration()));
    }

    [Fact]
    public void TryClaim_AGenerationFromBeforeAReset_IsRefused()
    {
        var old = LiveGeneration();

        _clock.Reset();

        Assert.False(_clock.TryClaim(old));
    }

    [Fact]
    public void TryTakeEnd_WhileTheScreenIsHolding_IsRefused()
    {
        _clock.Hold(Report(TimeSpan.Zero, Now));
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(_clock.TryTakeEnd(Report(TimeSpan.FromMinutes(3), Now), out _));
    }

    [Fact]
    public void TryTakeEnd_SampledWithinASecondOfATransportMove_IsRefused_AndASecondOnIsTaken()
    {
        var moved = Now;
        _clock.MarkTransportMoved();

        Assert.False(_clock.TryTakeEnd(Report(TimeSpan.FromMinutes(3), moved + TimeSpan.FromMilliseconds(999)), out _));
        Assert.True(_clock.TryTakeEnd(Report(TimeSpan.FromMinutes(3), moved + TimeSpan.FromSeconds(1)), out _));
    }

    [Fact]
    public void TryTakeEnd_HandsBackTheLiveGeneration()
    {
        _clock.Reset();
        var live = LiveGeneration();

        Assert.True(_clock.TryTakeEnd(Report(TimeSpan.FromMinutes(3), Now), out var generation));

        Assert.Equal(live, generation);
    }

    [Fact]
    public void TryAdvance_AfterTheClockStopped_IsRefused()
    {
        _clock.Start();
        _clock.Stop();

        Assert.False(_clock.TryAdvance(out _));
    }

    [Fact]
    public void TryAdvance_MovesThePlayheadBySongTime_FromTheLastTick()
    {
        _rate = 1.5;
        _clock.Start();

        _time.Advance(TimeSpan.FromSeconds(1));
        _clock.TryAdvance(out _);
        _time.Advance(TimeSpan.FromSeconds(1));
        _clock.TryAdvance(out _);

        Assert.Equal(TimeSpan.FromSeconds(3), _clock.Position);
    }

    [Fact]
    public void TryAdvance_WhileAwaitingTheDisplay_HoldsThePlayhead_UntilTheTimeoutRunsOut()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(5);
        _clock.Start();
        _clock.AwaitDisplayStart();

        _time.Advance(TimeSpan.FromSeconds(4));
        _clock.TryAdvance(out _);
        Assert.Equal(TimeSpan.Zero, _clock.Position);

        _time.Advance(TimeSpan.FromSeconds(1));
        _clock.TryAdvance(out _);
        Assert.Equal(TimeSpan.FromSeconds(1), _clock.Position);
    }

    // --- asking a silent screen again ---

    private DisplayStartWait Tick()
    {
        Assert.True(_clock.TryAdvance(out _, out var wait));
        return wait;
    }

    /// <summary>Halfway through the wait with no word from the screen, the play is asked for again,
    /// once; the playhead still holds, since the room has heard nothing yet.</summary>
    [Fact]
    public void AwaitingTheDisplay_HalfwayThroughTheWait_AsksAgainOnce()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        _clock.AwaitDisplayStart();

        _time.Advance(TimeSpan.FromSeconds(4.5));
        Assert.Equal(DisplayStartWait.None, Tick());

        _time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.Equal(DisplayStartWait.AskAgain, Tick());

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DisplayStartWait.None, Tick());
        Assert.Equal(TimeSpan.Zero, _clock.Position);
    }

    /// <summary>The end of the wait is where it always was: the clock gives up on the screen and
    /// runs, and says it did.</summary>
    [Fact]
    public void AwaitingTheDisplay_ToTheEndOfTheWait_GivesUpAndRuns()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        _clock.AwaitDisplayStart();
        _time.Advance(TimeSpan.FromSeconds(5));
        Tick();

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(DisplayStartWait.GaveUp, Tick());

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DisplayStartWait.None, Tick());
        // Credited from the tick before the wait ran out, as before: 5 s then, 1 s since.
        Assert.Equal(TimeSpan.FromSeconds(6), _clock.Position);
    }

    /// <summary>A tick that lands past the whole wait at once (a stalled timer) both asks and gives up.</summary>
    [Fact]
    public void AwaitingTheDisplay_OneTickPastTheWholeWait_AsksAndGivesUp()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        _clock.AwaitDisplayStart();

        _time.Advance(TimeSpan.FromSeconds(12));

        Assert.Equal(DisplayStartWait.AskAgain | DisplayStartWait.GaveUp, Tick());
    }

    [Fact]
    public void AwaitingTheDisplay_ThatReportsPlayingInTime_IsNeverAskedAgain()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        _clock.AwaitDisplayStart();
        _time.Advance(TimeSpan.FromSeconds(2));
        _clock.FollowReport(Report(TimeSpan.Zero, Now));

        _time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(DisplayStartWait.None, Tick());
    }

    /// <summary>A lead-in hold is the screen answering: it is holding the song on purpose, and a
    /// grace longer than half the wait must not be taken for a screen that never started.</summary>
    [Fact]
    public void AwaitingTheDisplay_ThatReportsHolding_IsNeverAskedAgain()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        _clock.AwaitDisplayStart();
        _time.Advance(TimeSpan.FromSeconds(1));
        _clock.Hold(new DisplayPlaybackStatus { Position = TimeSpan.Zero, IsPlaying = true, SampledAtUtc = Now });

        _time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(DisplayStartWait.None, Tick());
        Assert.Equal(TimeSpan.Zero, _clock.Position);
    }

    /// <summary>A hold sampled before the play went out is the song before, not this one answering.</summary>
    [Fact]
    public void AwaitingTheDisplay_AHoldSampledBeforeThePlay_StillAsksAgain()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        var before = Now - TimeSpan.FromSeconds(1);
        _clock.AwaitDisplayStart();
        _clock.Hold(new DisplayPlaybackStatus { Position = TimeSpan.Zero, IsPlaying = true, SampledAtUtc = before });

        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(DisplayStartWait.AskAgain, Tick());
    }

    /// <summary>Each play starts its own wait, with its own one ask.</summary>
    [Fact]
    public void AwaitingTheDisplay_AfterANewPlay_CanAskAgainOnceMore()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(10);
        _clock.Start();
        _clock.AwaitDisplayStart();
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(DisplayStartWait.AskAgain, Tick());

        _clock.AwaitDisplayStart();
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(DisplayStartWait.AskAgain, Tick());
    }

    [Fact]
    public void AwaitingTheDisplay_WithTheWaitTurnedOff_NeverAsks()
    {
        _displayStartTimeout = TimeSpan.Zero;
        _clock.Start();
        _clock.AwaitDisplayStart();

        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(DisplayStartWait.None, Tick());
    }

    [Fact]
    public void FollowReport_SampledBeforeThePlayWentOut_IsIgnored()
    {
        _displayStartTimeout = TimeSpan.FromSeconds(5);
        var played = Now;
        _clock.AwaitDisplayStart();

        _clock.FollowReport(Report(TimeSpan.FromSeconds(10), played - TimeSpan.FromSeconds(1)));

        Assert.Equal(TimeSpan.Zero, _clock.Position);
    }

    /// <summary>The screen reports every quarter second, so one sampled just before a seek can land
    /// just after it and drag the slider back to where the song was.</summary>
    [Fact]
    public void FollowReport_SampledBeforeASeek_LeavesThePlayheadAtTheSeek()
    {
        _clock.FollowReport(Report(TimeSpan.FromSeconds(5), Now));
        var sampledBeforeTheSeek = Now;
        _time.Advance(TimeSpan.FromMilliseconds(100));
        _clock.MarkTransportMoved();
        _clock.Position = TimeSpan.FromSeconds(80);

        _clock.FollowReport(Report(TimeSpan.FromSeconds(5.1), sampledBeforeTheSeek));

        Assert.Equal(TimeSpan.FromSeconds(80), _clock.Position);
    }

    [Fact]
    public void FollowReport_SampledAfterASeek_MovesThePlayhead()
    {
        _clock.MarkTransportMoved();
        _clock.Position = TimeSpan.FromSeconds(80);
        _time.Advance(TimeSpan.FromMilliseconds(250));

        _clock.FollowReport(Report(TimeSpan.FromSeconds(80.25), Now));

        Assert.Equal(TimeSpan.FromSeconds(80.25), _clock.Position);
    }

    [Fact]
    public void FollowReport_MovesThePlayheadOn_ByTheSongTimeSinceItWasSampled()
    {
        _rate = 2.0;

        _clock.FollowReport(Report(TimeSpan.FromSeconds(10), Now - TimeSpan.FromSeconds(2)));

        Assert.Equal(TimeSpan.FromSeconds(14), _clock.Position);
    }
}
