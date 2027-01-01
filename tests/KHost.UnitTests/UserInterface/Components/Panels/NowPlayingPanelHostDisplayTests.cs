using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The host's lyrics display in Now Playing: a square on the left of the panel's body, framing
/// the host display page, with the song's title, singer and controls beside it.</summary>
public class NowPlayingPanelHostDisplayTests : BunitContext
{
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    public NowPlayingPanelHostDisplayTests()
    {
        this.AddKHostTestDefaults(broker: _broker);

        _playback.State.Returns(PlaybackState.Playing);
        _playback.Position.Returns(TimeSpan.Zero);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Services.AddSingleton(venues);
        Services.AddSingleton(_playback);
        Services.AddSingleton(Substitute.For<KHost.Domain.Services.Playback.ICurrentAd>());
        Services.AddSingleton(Substitute.For<INextSingerCardService>());
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<ISingerQueueService>());
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(Substitute.For<IAdService>());
    }

    private void SongLoaded()
    {
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        _playback.CurrentMedia.Returns(new Media { Title = "Neon Harbor", FilePath = "/media/neon.mp4", Duration = TimeSpan.FromMinutes(3) });
        _playback.CurrentSingerName.Returns("Ana");
    }

    [Fact]
    public void ASongLoaded_TheSquareSitsLeftOfTheTitleSingerAndControls()
    {
        SongLoaded();

        var cut = Render<NowPlayingPanel>();

        var body = cut.Find(".kh-now-playing__body");
        var columns = body.Children;
        Assert.Equal(2, columns.Length);
        Assert.Contains("kh-host-display", columns[0].ClassList);
        Assert.Contains("kh-now-playing__main", columns[1].ClassList);
        Assert.Equal("Neon Harbor", columns[1].QuerySelector(".kh-now-playing__media-title")!.TextContent);
        Assert.NotNull(columns[1].QuerySelector(".kh-now-playing__controls"));
        Assert.NotNull(columns[1].QuerySelector(".kh-now-playing__progress-section"));
    }

    // Between songs it stays, showing what the room shows (or that nothing plays).
    [Fact]
    public void NothingLoaded_TheSquareStaysBesideTheEmptyRow()
    {
        var cut = Render<NowPlayingPanel>();

        var columns = cut.Find(".kh-now-playing__body").Children;
        Assert.Contains("kh-host-display", columns[0].ClassList);
        Assert.NotNull(columns[1].QuerySelector(".kh-now-playing__empty"));
    }

    // The console's app:// scheme answers unknown paths with the console, so the page is framed from
    // the host's own web address, as Edit Venue's preview is.
    [Fact]
    public void TheSquare_FramesTheHostDisplayPageOnTheHostsAddress()
    {
        var options = Substitute.For<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>();
        options.CurrentValue.Returns(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://localhost:5251/" });
        Services.AddSingleton(options);

        var cut = Render<HostLyricsDisplay>();

        Assert.Equal("http://localhost:5251" + HostDisplayEndpoints.Path, cut.Find("iframe.kh-host-display__frame").GetAttribute("src"));
    }

    // The console adds its own word on whether the square can be seen, and lets go when the panel goes.
    [Fact]
    public async Task TheSquare_IsWatchedWhileItIsThere()
    {
        var module = JSInterop.SetupModule(HostLyricsDisplay.Module);
        module.SetupVoid("attach", _ => true).SetVoidResult();
        module.SetupVoid("detach", _ => true).SetVoidResult();

        Render<HostLyricsDisplay>();
        Assert.Single(module.Invocations, i => i.Identifier == "attach");

        await DisposeComponentsAsync();
        Assert.Single(module.Invocations, i => i.Identifier == "detach");
    }
}
