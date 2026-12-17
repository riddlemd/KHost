using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>An ad is nobody's turn, so the song's transport isn't drawn over it; without a Stop of
/// its own a host who started the wrong spot (or has a singer ready) could only wait it out. The
/// ad's Stop is the song's Stop button (same look, same Ctrl/Cmd+Backspace hook) and calls the
/// ordinary <see cref="IPlaybackService.StopAsync"/>. No Pause and no seek for an ad.</summary>
public class NowPlayingPanelAdStopTests : BunitContext
{
    private const string StopSelector = "[data-kh-shortcut='stop']";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();

    public NowPlayingPanelAdStopTests()
    {
        this.AddKHostTestDefaults();

        _playback.Position.Returns(TimeSpan.Zero);
        _playback.IsPlayingAd.Returns(true);
        _playback.State.Returns(PlaybackState.Playing);
        _playback.CurrentPerformance.Returns((Performance?)null);
        _playback.CurrentMedia.Returns(new Media { FilePath = "/media/spot.png", Title = "Happy Hour", Format = "PNG" });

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

        var currentAd = Substitute.For<KHost.Domain.Services.Playback.ICurrentAd>();
        currentAd.Title.Returns("Happy Hour");
        Services.AddSingleton(currentAd);
    }

    [Fact]
    public async Task WhileAnAdPlays_StopEndsItThroughTheOrdinaryStop()
    {
        var cut = Render<NowPlayingPanel>();

        await cut.InvokeAsync(() => cut.Find(StopSelector).Click());

        await _playback.Received(1).StopAsync();
    }

    [Fact]
    public void WhileAnAdPlays_StopLooksLikeTheSongsStop_BesideTheAdLine()
    {
        var cut = Render<NowPlayingPanel>();

        var stop = cut.Find(StopSelector);
        Assert.Contains("kh-now-playing__btn--stop", stop.ClassName);
        Assert.NotNull(stop.QuerySelector(".bi-stop-fill"));
        Assert.Equal("Stop the ad (Ctrl+Backspace)", stop.GetAttribute("title"));
        Assert.False(stop.HasAttribute("disabled"));

        // The ad line is still there, and the stop sits at the end of its row like the song's does.
        Assert.Contains("Ad playing: Happy Hour", cut.Find(".kh-now-playing__empty-text").TextContent);
        // Cut to three lines beside the buttons when long; the hover keeps the whole name.
        Assert.Equal("Ad playing: Happy Hour", cut.Find(".kh-now-playing__ad").GetAttribute("title"));
        Assert.Single(cut.FindAll(".kh-now-playing__empty > .kh-now-playing__controls " + StopSelector));
    }

    [Fact]
    public void WhileAnAdPlays_OffersNoPauseAndNoSeek()
    {
        var cut = Render<NowPlayingPanel>();

        Assert.Empty(cut.FindAll("[data-kh-shortcut='pause-resume']"));
        Assert.Empty(cut.FindAll(".kh-now-playing__progress-track--seekable"));
    }

    /// <summary>The song's Stop is disabled while the stop fades, and shortcuts.js leaves a
    /// disabled target alone: that is what keeps a second press from stopping twice.</summary>
    [Fact]
    public void AnAdFadingOut_StopIsDisabled()
    {
        _playback.State.Returns(PlaybackState.Stopping);

        var stop = Render<NowPlayingPanel>().Find(StopSelector);

        Assert.True(stop.HasAttribute("disabled"));
        Assert.Equal("Fading out…", stop.GetAttribute("title"));
    }

    /// <summary>Disabled while the ad is still starting (StopAsync ignores it then), so the hover
    /// says why rather than offering the chord.</summary>
    [Fact]
    public void AnAdStillStarting_StopIsDisabled_AndSaysWhy()
    {
        _playback.State.Returns(PlaybackState.Stopped);

        var stop = Render<NowPlayingPanel>().Find(StopSelector);

        Assert.True(stop.HasAttribute("disabled"));
        Assert.Equal("The ad is starting", stop.GetAttribute("title"));
    }

    [Fact]
    public void NoAd_NothingLoaded_NoStop()
    {
        _playback.IsPlayingAd.Returns(false);
        _playback.CurrentMedia.Returns((Media?)null);
        _playback.State.Returns(PlaybackState.Stopped);

        Assert.Empty(Render<NowPlayingPanel>().FindAll(StopSelector));
    }
}
