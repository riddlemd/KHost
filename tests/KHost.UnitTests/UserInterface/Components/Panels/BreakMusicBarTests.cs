using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Playback;
using KHost.Abstractions.Messaging.Messages;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Driven through real clicks: a dead-wired handler passes when called directly.</summary>
public class BreakMusicBarTests : BunitContext
{
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IAdService _ads = Substitute.For<IAdService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IBreakMusicProvider _provider = Substitute.For<IBreakMusicProvider>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    public BreakMusicBarTests()
    {
        this.AddKHostTestDefaults(broker: _broker, flash: _flash, dialogs: _dialogs);

        _breakMusic.ActiveProvider.Returns(_provider);
        // Stands in for the host's own library provider by default, which is what every existing
        // test here exercises; tests for a plugin provider substitute a second, distinct instance.
        _breakMusic.LibraryProvider.Returns(_provider);
        _breakMusic.Providers.Returns([_provider]);
        _breakMusic.State.Returns(BreakMusicState.Stopped);
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _playback.HasConnectedScreenAsync().Returns(Task.FromResult(true));

        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(_ads);
        Services.AddSingleton(_playback);
    }

    private IRenderedComponent<BreakMusicBar> Render() => Render<BreakMusicBar>();

    /// <summary>The singer's-song "Stop after the last lyric" toggle sits right beside play/pause.</summary>
    [Theory]
    [InlineData(BreakMusicState.Stopped, "Play break music")]
    [InlineData(BreakMusicState.Playing, "Pause break music")]
    public void TheOutroStopToggle_SitsBesidePlayPause(BreakMusicState state, string playTitle)
    {
        _breakMusic.State.Returns(state);

        var toggle = Render().Find(".kh-break-music-bar__controls > button[aria-label='Stop after the last lyric']");

        Assert.Equal(playTitle, toggle.NextElementSibling!.GetAttribute("title"));
    }

    /// <summary>The venue settings a host changes mid-show come first, then a divider, then the
    /// bed's own controls: during a singer's song, crossfade | ♫↗, play/pause, skip, ad.</summary>
    [Fact]
    public void TheVenueSettings_LeadTheControls_BeforeADivider()
    {
        var controls = Render().Find(".kh-break-music-bar__controls").Children;

        Assert.NotNull(controls[0].QuerySelector("button[aria-label=\"During a singer's song\"]"));
        Assert.Equal("Singer break crossfade", controls[1].GetAttribute("aria-label"));
        Assert.True(controls[2].ClassList.Contains("kh-break-music-bar__divider"));
        Assert.Equal("Stop after the last lyric", controls[3].GetAttribute("aria-label"));
    }

    [Fact]
    public void WithNoProvider_TheBarIsNotRendered()
    {
        _breakMusic.ActiveProvider.Returns((IBreakMusicProvider?)null);

        Assert.Empty(Render().FindAll(".kh-break-music-bar"));
    }

    /// <summary>A provider reporting no track once read "Break music off" over audible music.</summary>
    [Fact]
    public void WhilePlayingAProviderThatNamesNoTrack_TheBarSaysItIsPlaying()
    {
        _provider.DisplayName.Returns("Spotify");
        _breakMusic.State.Returns(BreakMusicState.Playing);
        _breakMusic.CurrentTrack.Returns((BreakMusicTrack?)null);

        var text = Render().Find(".kh-break-music-bar__title").TextContent;

        Assert.Contains("Playing", text);
        Assert.Contains("Spotify", text);
        Assert.DoesNotContain("off", text);
    }

    [Fact]
    public void TheBandNamesItself_WhateverIsPlayingOnIt()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "House Record", Artist = "DJ" });

        // The band sits under a heading that says Now Playing, which is the song. Without this the
        // row is a second track and three buttons with nothing saying whose they are.
        Assert.Equal("Break Music", Render().Find(".kh-break-music-bar__label").TextContent);
    }

    [Fact]
    public void TheBandNamesItself_EvenWithNoTrackToShow()
    {
        _breakMusic.State.Returns(BreakMusicState.Stopped);
        _breakMusic.CurrentTrack.Returns((BreakMusicTrack?)null);

        Assert.Equal("Break Music", Render().Find(".kh-break-music-bar__label").TextContent);
    }

    [Fact]
    public void WhilePlayingAProviderThatNamesATrack_TheBarShowsTheTrack()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "House Record", Artist = "DJ" });

        Assert.Equal("House Record", Render().Find(".kh-break-music-bar__title").TextContent);
    }

    [Theory]
    [InlineData(BreakMusicState.Paused, "paused")]
    [InlineData(BreakMusicState.Suspended, "waiting")]
    [InlineData(BreakMusicState.Stopped, "off")]
    public void WithNoTrackNamed_EachStateDescribesItself(BreakMusicState state, string expected)
    {
        _breakMusic.State.Returns(state);
        _breakMusic.CurrentTrack.Returns((BreakMusicTrack?)null);

        Assert.Contains(expected, Render().Find(".kh-break-music-bar__title").TextContent);
    }

    /// <summary>A generic "nothing played" once sent a host hunting for an unplugged screen.</summary>
    [Fact]
    public void PlayAd_WithNoScreenConnected_SaysSo()
    {
        _ads.IsConfigured.Returns(true);
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.HasConnectedScreenAsync().Returns(Task.FromResult(false));

        Render().Find("[title='Play an ad now']").Click();

        _flash.Received(1).Show(
            Arg.Is<string>(message => message.Contains("no screen", StringComparison.OrdinalIgnoreCase)),
            FlashType.Warning);
    }

    [Fact]
    public void PlayAd_WithAScreenConnected_BlamesThePlaylistInstead()
    {
        _ads.IsConfigured.Returns(true);
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.HasConnectedScreenAsync().Returns(Task.FromResult(true));

        Render().Find("[title='Play an ad now']").Click();

        _flash.Received(1).Show(
            Arg.Is<string>(message => message.Contains("playlist", StringComparison.OrdinalIgnoreCase)),
            FlashType.Warning);
    }

    /// <summary>A song on its way up refuses the ad before anything is picked, so the playlist is
    /// not what stopped it.</summary>
    [Fact]
    public void PlayAd_RefusedWhileASongLoads_SaysASongIsLoading()
    {
        var loading = Substitute.For<IPlaybackService, ISongLoading>();
        loading.HasConnectedScreenAsync().Returns(Task.FromResult(true));
        ((ISongLoading)loading).SongIsLoading.Returns(true);
        Services.AddSingleton(loading);
        _ads.IsConfigured.Returns(true);
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        Render().Find("[title='Play an ad now']").Click();

        _flash.Received(1).Show(
            Arg.Is<string>(message => message.Contains("a song is loading", StringComparison.OrdinalIgnoreCase)
                && !message.Contains("playlist", StringComparison.OrdinalIgnoreCase)),
            FlashType.Warning);
    }

    // Pressed over a singer, it could only ever be refused.
    [Fact]
    public void AdButton_WhileASongIsLoaded_IsDisabled()
    {
        _ads.IsConfigured.Returns(true);
        _playback.CurrentPerformance.Returns(new Performance());

        var button = Render().Find("[aria-label='Play an ad now']");

        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("Ads wait for the gap after a song", button.GetAttribute("title"));
    }

    [Fact]
    public void AdButton_OnceTheSongEnds_ComesBack()
    {
        _ads.IsConfigured.Returns(true);
        _playback.CurrentPerformance.Returns(new Performance());
        var cut = Render();

        _playback.CurrentPerformance.Returns((Performance?)null);
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => Assert.False(cut.Find("[aria-label='Play an ad now']").HasAttribute("disabled")));
    }

    // Left to the error boundary, one bad ad file replaced the whole console until a reload.
    [Fact]
    public void PlayAd_ThatFailsToLoad_ShowsTheErrorInsteadOfThrowing()
    {
        var error = new KHostException("KHost couldn't prepare the ad.", "Check the file.", "KH-STREAM-OPEN");
        _ads.IsConfigured.Returns(true);
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns<Task<bool>>(_ => throw error);

        Render().Find("[title='Play an ad now']").Click();

        _dialogs.Received(1).ShowErrorAsync(error, Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>());
        _flash.DidNotReceive().Show(Arg.Any<string>(), Arg.Any<FlashType>());
    }

    [Fact]
    public void PlayAd_ThatPlayed_SaysNothing()
    {
        _ads.IsConfigured.Returns(true);
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));

        Render().Find("[title='Play an ad now']").Click();

        _flash.DidNotReceive().Show(Arg.Any<string>(), Arg.Any<FlashType>());
    }

    [Fact]
    public void PlayButton_WhenStopped_StartsBreakMusic()
    {
        Render().Find("[title='Play break music']").Click();

        _breakMusic.Received(1).StartAsync(Arg.Any<CancellationToken>());
    }

    // Resume, not restart: a host who paused for an announcement should not lose their place in
    // the playlist.
    [Fact]
    public void PlayButton_WhenPaused_ResumesRatherThanRestarting()
    {
        _breakMusic.State.Returns(BreakMusicState.Paused);

        Render().Find("[title='Play break music']").Click();

        _breakMusic.Received(1).ResumeAsync(Arg.Any<CancellationToken>());
        _breakMusic.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void PauseButton_WhilePlaying_PausesBreakMusic()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);

        Render().Find("[title='Pause break music']").Click();

        _breakMusic.Received(1).PauseAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void SkipButton_WhilePlaying_SkipsTheTrack()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);

        Render().Find("[title='Skip to the next track']").Click();

        _breakMusic.Received(1).SkipAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void SkipButton_WhenStopped_IsDisabled()
    {
        var skip = Render().Find("[title='Skip to the next track']");

        Assert.True(skip.HasAttribute("disabled"));
    }

    // The room's mixer sets the level, so the bar carries no fader of its own.
    [Fact]
    public void TheBar_HasNoVolumeControl()
        => Assert.Empty(Render().FindAll("input[type=range]"));

    [Fact]
    public void CurrentTrack_IsShown()
    {
        _provider.CurrentTrack.Returns(new BreakMusicTrack { Title = "Elevator Jazz", Artist = "Someone" });
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "Elevator Jazz", Artist = "Someone" });

        var markup = Render().Markup;

        Assert.Contains("Elevator Jazz", markup);
        Assert.Contains("Someone", markup);
    }

    [Fact]
    public void AdButton_IsHidden_WhenTheVenueRunsNoAds()
    {
        _ads.IsConfigured.Returns(false);

        Assert.Empty(Render().FindAll("[title='Play an ad now']"));
    }

    [Fact]
    public void AdButton_WhenConfigured_PlaysAnAd()
    {
        _ads.IsConfigured.Returns(true);

        Render().Find("[title='Play an ad now']").Click();

        _ads.Received(1).PlayNowAsync(Arg.Any<CancellationToken>());
    }

    // Otherwise the button looks broken and the fix is two pages away.
    [Fact]
    public void PlayButton_WithNothingToPlay_SaysSo()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        Render().Find("[title='Play break music']").Click();

        // Both causes named: a missing playlist and a missing screen are indistinguishable here.
        // _provider doubles as the library provider by default (see the constructor).
        _flash.Received(1).Show(
            Arg.Is<string>(m => m.Contains("playlist") && m.Contains("screen")), FlashType.Warning);
    }

    // A plugin provider that throws KHostException is the one channel a provider has to explain
    // a refusal that looks nothing like the library provider's own advice.
    [Fact]
    public void PlayButton_WhenTheProviderThrowsWithAReason_ShowsThatReason()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(
                new KHostException("Spotify Connect runs on Windows only for now.", "", "KH-SPOTIFY-OS")));

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show(
            Arg.Is<string>(m => m.Contains("Spotify Connect runs on Windows only for now.")),
            FlashType.Warning);
    }

    // A plugin provider that returns false with no exception gets a generic message naming
    // itself, not the library provider's playlist/screen advice, which may not apply to it at all.
    [Fact]
    public void PlayButton_WithAPluginProviderAndNoReason_NamesTheProviderGenerically()
    {
        var plugin = Substitute.For<IBreakMusicProvider>();
        plugin.DisplayName.Returns("Spotify");

        _breakMusic.ActiveProvider.Returns(plugin);
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show(
            Arg.Is<string>(m => m.Contains("Spotify") && m.Contains("did not start")
                && !m.Contains("playlist")),
            FlashType.Warning);
    }

    [Fact]
    public void PlayButton_WhileASongIsLoaded_NamesTheSong()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.CurrentPerformance.Returns(new Performance());

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show(Arg.Is<string>(m => m.Contains("a song is loaded")), FlashType.Warning);
    }

    [Fact]
    public void PlayButton_WhenPausedAndASongIsLoaded_StillSaysSo()
    {
        // Resume returns nothing, so this path once refused in silence and read as a dead button.
        _breakMusic.State.Returns(BreakMusicState.Paused);
        _playback.CurrentPerformance.Returns(new Performance());

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show(Arg.Is<string>(m => m.Contains("a song is loaded")), FlashType.Warning);
    }

    [Fact]
    public void SkipButton_WhileASongIsLoaded_SaysItDidNotSkip()
    {
        _breakMusic.State.Returns(BreakMusicState.Paused);
        _playback.CurrentPerformance.Returns(new Performance());

        Render().Find("[title='Skip to the next track']").Click();

        _flash.Received(1).Show(Arg.Is<string>(m => m.Contains("did not skip")), FlashType.Warning);
    }

    // An ad with sound takes the room as a song does, and the bed refuses Play and Skip until it
    // ends; the playlist-and-screen advice sent a host looking for a fault that wasn't there.
    [Fact]
    public void PlayButton_WhileAnAdPlays_SaysAnAdIsPlaying()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.IsPlayingAd.Returns(true);
        // A sound with no picture: nothing on screen, all of it in the room.
        _playback.CurrentMedia.Returns((Media?)null);

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show("Break music did not start: an ad is playing.", FlashType.Warning);
    }

    [Fact]
    public void PlayButton_WhileAVideoAdPlays_SaysAnAdIsPlaying()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns(AdVisual("MP4"));

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show("Break music did not start: an ad is playing.", FlashType.Warning);
    }

    /// <summary>A still's voiceover suspended the bed that was playing: the ad holds the room.</summary>
    [Fact]
    public void PlayButton_WhileAStillsVoiceoverHoldsTheBed_SaysAnAdIsPlaying()
    {
        _breakMusic.State.Returns(BreakMusicState.Suspended);
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns(AdVisual("PNG"));

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show("Break music did not start: an ad is playing.", FlashType.Warning);
    }

    /// <summary>A silent still leaves the bed free, so a refusal under it is the provider's own:
    /// blaming the ad sent the host waiting for it to end.</summary>
    [Fact]
    public void PlayButton_UnderASilentStill_SaysTheProvidersReason()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new KHostException("not signed in", "", "KH-TEST")));
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns(AdVisual("PNG"));

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show("Break music did not start: not signed in", FlashType.Warning);
    }

    [Fact]
    public void PlayButton_UnderASilentStill_WithNoReason_GivesThePlaylistAdvice()
    {
        _breakMusic.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns(AdVisual("PNG"));

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show(
            "Break music did not start: check this venue has a playlist and a screen is connected.", FlashType.Warning);
    }

    private static Media AdVisual(string format)
        => new() { Id = Guid.NewGuid(), FilePath = $"/media/spot.{format.ToLowerInvariant()}", Title = "Spot", Format = format };

    [Fact]
    public void PlayButton_WhenPausedAndAnAdPlays_SaysAnAdIsPlaying()
    {
        _breakMusic.State.Returns(BreakMusicState.Paused);
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns((Media?)null);

        Render().Find("[title='Play break music']").Click();

        _flash.Received(1).Show("Break music did not start: an ad is playing.", FlashType.Warning);
    }

    [Fact]
    public void SkipButton_WhileAnAdTakesTheRoom_SaysItDidNotSkip()
    {
        _breakMusic.State.Returns(BreakMusicState.Suspended);
        _playback.IsPlayingAd.Returns(true);

        Render().Find("[title='Skip to the next track']").Click();

        _flash.Received(1).Show("Break music did not skip: an ad is playing.", FlashType.Warning);
    }

    /// <summary>A silent still leaves the bed playing under it, and a skip there works: a provider
    /// that names no track would otherwise read as refused.</summary>
    [Fact]
    public void SkipButton_UnderASilentAd_SaysNothing()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);
        _playback.IsPlayingAd.Returns(true);

        Render().Find("[title='Skip to the next track']").Click();

        _flash.DidNotReceive().Show(Arg.Any<string>(), Arg.Any<FlashType>());
    }

    [Fact]
    public void AdButton_WhenNothingPlays_SaysSo()
    {
        _ads.IsConfigured.Returns(true);
        _ads.PlayNowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        Render().Find("[title='Play an ad now']").Click();

        _flash.Received(1).Show(Arg.Any<string>(), FlashType.Warning);
    }

    [Fact]
    public async Task BreakMusicChanged_RedrawsTheBar()
    {
        var rendered = Render();

        _breakMusic.State.Returns(BreakMusicState.Playing);
        await _broker.PublishAsync(new BreakMusicChanged());

        rendered.WaitForAssertion(() => Assert.NotEmpty(rendered.FindAll("[title='Pause break music']")));
    }
}
