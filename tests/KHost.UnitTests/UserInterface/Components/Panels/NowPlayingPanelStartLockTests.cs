using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>A double click on Play next (or a queue ▶) lands its second click on whatever the
/// panel draws there once the song loads: Pause or Stop. For two seconds after a song starts,
/// Pause/Play, Stop and the progress bar ignore clicks; the buttons look as usual. The shortcuts
/// click these same buttons (<c>shortcuts.js</c>), so they are held off too.</summary>
public class NowPlayingPanelStartLockTests : BunitContext
{
    private const string PauseResumeSelector = "[data-kh-shortcut='pause-resume']";
    private const string StopSelector = "[data-kh-shortcut='stop']";
    private const string RestartSelector = "[data-kh-shortcut='restart']";
    private const string SeekSelector = ".kh-now-playing__progress-track--seekable";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-05T20:00:00Z"));

    public NowPlayingPanelStartLockTests()
    {
        this.AddKHostTestDefaults(broker: _broker);
        Services.AddSingleton<TimeProvider>(_clock);

        _playback.Position.Returns(TimeSpan.Zero);
        _playback.State.Returns(PlaybackState.Stopped);
        _playback.HasConnectedScreenAsync().Returns(true);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Services.AddSingleton(venues);
        Services.AddSingleton(_playback);
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<INextSingerCardService>());
        Services.AddSingleton(Substitute.For<ISingerQueueService>());
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(Substitute.For<IAdService>());

        JSInterop.SetupModule("/js/seek-bar.js").Setup<double>("fractionFromClick", _ => true).SetResult(0.5);
    }

    [Fact]
    public void JustStarted_PauseDoesNothing()
    {
        var cut = RenderThenStart();

        cut.Find(PauseResumeSelector).Click();

        _playback.DidNotReceive().PauseAsync();
    }

    [Fact]
    public void JustStarted_StopDoesNothing()
    {
        var cut = RenderThenStart();

        cut.Find(StopSelector).Click();

        _playback.DidNotReceive().StopAsync();
    }

    [Fact]
    public async Task JustStarted_ClickingTheProgressBarDoesNotJump()
    {
        var cut = RenderThenStart();

        await cut.Find(SeekSelector).ClickAsync(new MouseEventArgs { ClientX = 10 });

        await _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    /// <summary>The look stays as it always is: the user chose normal-looking buttons.</summary>
    [Fact]
    public void JustStarted_TheButtonsLookAsUsual()
    {
        var cut = RenderThenStart();

        Assert.False(cut.Find(PauseResumeSelector).HasAttribute("disabled"));
        Assert.False(cut.Find(StopSelector).HasAttribute("disabled"));
    }

    [Fact]
    public async Task TwoSecondsLater_PauseStopAndJumpWork()
    {
        var cut = RenderThenStart();

        _clock.Advance(TimeSpan.FromSeconds(2));

        cut.Find(PauseResumeSelector).Click();
        await cut.Find(SeekSelector).ClickAsync(new MouseEventArgs { ClientX = 10 });
        cut.Find(StopSelector).Click();

        await _playback.Received(1).PauseAsync();
        await _playback.Received(1).SeekAsync(TimeSpan.FromMinutes(1.5));
        await _playback.Received(1).StopAsync();
    }

    [Fact]
    public void JustUnderTwoSeconds_StillLocked()
    {
        var cut = RenderThenStart();

        _clock.Advance(TimeSpan.FromSeconds(1.9));
        cut.Find(StopSelector).Click();

        _playback.DidNotReceive().StopAsync();
    }

    [Fact]
    public void JustStarted_RestartDoesNothing()
    {
        var cut = RenderThenStart();

        cut.Find(RestartSelector).Click();

        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
        _playback.DidNotReceive().PlayAsync();
    }

    /// <summary>Restart jumps to the start and plays, whether the song was playing or paused.</summary>
    [Theory]
    [InlineData(PlaybackState.Playing)]
    [InlineData(PlaybackState.Paused)]
    [InlineData(PlaybackState.Stopping)]
    public void Restart_JumpsToTheStartAndPlays(PlaybackState state)
    {
        var cut = RenderThenStart();
        _clock.Advance(TimeSpan.FromSeconds(30));
        _playback.State.Returns(state);
        _broker.Announce(new PlaybackChanged());

        cut.Find(RestartSelector).Click();

        Received.InOrder(() =>
        {
            _playback.SeekAsync(TimeSpan.Zero);
            _playback.PlayAsync();
        });
    }

    /// <summary>With no screen to play on, Restart says so like Play does, and moves nothing.</summary>
    [Fact]
    public void Restart_NoScreen_MovesNothing()
    {
        var cut = RenderThenStart();
        _clock.Advance(TimeSpan.FromSeconds(30));
        _playback.HasConnectedScreenAsync().Returns(false);

        cut.Find(RestartSelector).Click();

        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
        _playback.DidNotReceive().PlayAsync();
    }

    /// <summary>With no song loaded the transport gives way to "No song loaded", Restart with it.</summary>
    [Fact]
    public void NoSong_NoRestart()
    {
        var cut = Render<NowPlayingPanel>();

        Assert.Empty(cut.FindAll(RestartSelector));
    }

    [Fact]
    public void Restart_SitsJustLeftOfPlay()
    {
        var cut = RenderThenStart();

        Assert.NotNull(cut.Find($"{RestartSelector} + {PauseResumeSelector}"));
        Assert.NotNull(cut.Find(RestartSelector).QuerySelector(".bi-arrow-counterclockwise"));
    }

    /// <summary>The lock counts from when the song actually plays, not from the load before it.</summary>
    [Fact]
    public void LoadedThenPlayedLater_TheLockCountsFromThePlay()
    {
        var cut = Render<NowPlayingPanel>();
        Load(PlaybackState.Paused);

        _clock.Advance(TimeSpan.FromSeconds(3));
        Play();
        _clock.Advance(TimeSpan.FromSeconds(1));
        cut.Find(StopSelector).Click();

        _playback.DidNotReceive().StopAsync();
    }

    /// <summary>A song that loads but never plays (the play failed) mustn't leave Stop dead.</summary>
    [Fact]
    public void LoadedButNeverPlayed_UnlocksTwoSecondsAfterTheLoad()
    {
        var cut = Render<NowPlayingPanel>();
        Load(PlaybackState.Paused);

        _clock.Advance(TimeSpan.FromSeconds(2));
        cut.Find(StopSelector).Click();

        _playback.Received(1).StopAsync();
    }

    /// <summary>Opening the console (or reloading it) mid-song is not a song starting.</summary>
    [Fact]
    public void OpenedMidSong_NothingIsLocked()
    {
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        _playback.CurrentMedia.Returns(Song());
        _playback.State.Returns(PlaybackState.Playing);

        var cut = Render<NowPlayingPanel>();
        cut.Find(StopSelector).Click();

        _playback.Received(1).StopAsync();
    }

    /// <summary>Resuming after a pause is not a start: a host pausing and resuming isn't held off.</summary>
    [Fact]
    public void ResumedAfterAPause_NothingIsLocked()
    {
        var cut = RenderThenStart();
        _clock.Advance(TimeSpan.FromSeconds(5));

        _playback.State.Returns(PlaybackState.Paused);
        _broker.Announce(new PlaybackChanged());
        Play();

        cut.Find(PauseResumeSelector).Click();

        _playback.Received(1).PauseAsync();
    }

    [Fact]
    public void TheNextSong_LocksAgain()
    {
        var cut = RenderThenStart();
        _clock.Advance(TimeSpan.FromSeconds(30));

        Load(PlaybackState.Playing);
        cut.Find(StopSelector).Click();

        _playback.DidNotReceive().StopAsync();
    }

    /// <summary>A cut mark sits on the bar, so the bar's lock holds it too: a double click on Play
    /// next must not switch a cut every later singer of the song gets.</summary>
    [Fact]
    public void JustStarted_ACutMarkDoesNothing()
    {
        var (plans, media) = ShortSong();
        var cut = Render<NowPlayingPanel>();
        StartShort(media);

        _clock.Advance(TimeSpan.FromSeconds(0.5));
        cut.FindAll(".kh-now-playing__cut")[0].Click();

        plans.DidNotReceiveWithAnyArgs().SetCutAsync(default, default, default);
    }

    [Fact]
    public void TwoSecondsLater_ACutMarkSwitchesItsCut()
    {
        var (plans, media) = ShortSong();
        var cut = Render<NowPlayingPanel>();
        StartShort(media);

        _clock.Advance(TimeSpan.FromSeconds(2));
        cut.FindAll(".kh-now-playing__cut")[0].Click();

        plans.Received(1).SetCutAsync(media.Id, 0, false);
    }

    /// <summary>A 100 s song jumping 40 → 60, with its short version set as a load sets it.</summary>
    private (IShortModePlans Plans, Media Media) ShortSong()
    {
        var media = new Media { Id = Guid.NewGuid(), Title = "War Pigs", FilePath = "/karafun/17570.kit", Duration = TimeSpan.FromSeconds(100) };
        var plan = new ShortPlan { RulesVersion = 1, AudioHash = "x", DurationSeconds = 100, Cuts = [new ShortCut(40, 60, 0.9, 0)] };
        var plans = Services.GetRequiredService<IShortModePlans>();
        plans.Read(media.Id).Returns(plan);
        Services.GetRequiredService<IShortPlayback>().Set(media.Id, plan.Timeline());
        return (plans, media);
    }

    private void StartShort(Media media)
    {
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid(), MediaId = media.Id, Short = true });
        _playback.CurrentMedia.Returns(media);
        _playback.State.Returns(PlaybackState.Paused);
        _broker.Announce(new PlaybackChanged());
        Play();
    }

    private IRenderedComponent<NowPlayingPanel> RenderThenStart()
    {
        var cut = Render<NowPlayingPanel>();
        Load(PlaybackState.Paused);
        Play();
        return cut;
    }

    /// <summary>What the service does on a load: a new performance, then the announcement.</summary>
    private void Load(PlaybackState state)
    {
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        _playback.CurrentMedia.Returns(Song());
        _playback.State.Returns(state);
        _broker.Announce(new PlaybackChanged());
    }

    private void Play()
    {
        _playback.State.Returns(PlaybackState.Playing);
        _broker.Announce(new PlaybackChanged());
    }

    private static Media Song() => new() { Title = "Africa", FilePath = "/media/africa.mp4", Duration = TimeSpan.FromMinutes(3) };
}
