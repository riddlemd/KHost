using Microsoft.Extensions.Logging.Abstractions;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services.Messaging;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using KHost.Domain.Services.ShortMode;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components.Web;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Now Playing for a song playing its short version (Beta: short mode): War Pigs, 7:56
/// starting at 0:54 and jumping 1:53 → 2:06 and 3:14 → 4:26, so 5:36 long.</summary>
public class NowPlayingPanelShortTests : BunitContext
{
    private const string ArtistSelector = ".kh-now-playing__artist";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly ITimedLyricsService _lyrics = Substitute.For<ITimedLyricsService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private AppSettings _settings = new();

    public NowPlayingPanelShortTests()
    {
        this.AddKHostTestDefaults(broker: _broker, dialogs: _dialogs);

        _playback.State.Returns(PlaybackState.Playing);
        _playback.Position.Returns(TimeSpan.Zero);

        // The header hosts SongControls, which reads the control shape from the machine settings;
        // without one registered every render of this panel throws.
        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(_ => _settings);

        // The panel reads the venue's say on whether a name queued with a song is honoured.

        var venues = Substitute.For<IVenuesService>();

        venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Services.AddSingleton(venues);

        Services.AddSingleton(_playback);

        Services.AddSingleton(Substitute.For<INextSingerCardService>());

        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<ISingerQueueService>());
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(_lyrics);

        // The break music controls ride this panel's header, so their services have to resolve
        // even in tests that only care about the song; naming no provider keeps the bar out of scope.
        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(Substitute.For<IAdService>());

        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid(), MediaId = _media.Id, Short = true });
        _playback.CurrentMedia.Returns(_media);
        _plans.Read(_media.Id).Returns(WarPigs);
        _shortPlayback = new ShortPlayback(_broker);
        _shortPlayback.Set(_media.Id, WarPigs.Timeline());
        Services.AddSingleton(_plans);
        Services.AddSingleton<IShortPlayback>(_shortPlayback);
    }

    private readonly Media _media = new() { Id = Guid.NewGuid(), Title = "War Pigs", FilePath = "/karafun/17570.kit", Duration = TimeSpan.FromSeconds(476) };
    private readonly IShortModePlans _plans = Substitute.For<IShortModePlans>();
    private readonly ShortPlayback _shortPlayback;

    private static readonly ShortPlan WarPigs = new()
    {
        RulesVersion = 1,
        AudioHash = "x",
        DurationSeconds = 476,
        Intro = new ShortIntro(54.7),
        Cuts = [new ShortCut(113.81, 126.95, 0.853, 1.28), new ShortCut(194.75, 266.4, 0.774, 0)],
    };

    private string Length(IRenderedComponent<NowPlayingPanel> panel) => panel.FindAll(".kh-now-playing__time")[1].TextContent.Trim();

    /// <summary>The panel is built again on every return to the dashboard; the seek bar's script
    /// must not stay pinned in the page for the rest of the night.</summary>
    [Fact]
    public void AShortSong_ShowsTheShortLength()
        => Assert.Equal("5:36", Length(Render<NowPlayingPanel>()));

    [Fact]
    public void ASongInFull_ShowsItsOwnLength()
    {
        _shortPlayback.Set(null, null);

        Assert.Equal("7:56", Length(Render<NowPlayingPanel>()));
    }

    [Fact]
    public void AShortSong_MarksEachJumpWhereItHappens()
    {
        var marks = Render<NowPlayingPanel>().FindAll(".kh-now-playing__cut");

        Assert.Equal(2, marks.Count);
        // 1:53 is 59.11 s into the short version (1:53 − 0:54.7), of 336.51 s.
        Assert.Contains("--kh-cut-at: 17.6", marks[0].GetAttribute("style"));
        Assert.All(marks, mark => Assert.Contains("kh-now-playing__cut--ahead", mark.ClassName));
    }

    [Fact]
    public void AJumpStillAhead_SwitchesOffWhenClicked()
    {
        Render<NowPlayingPanel>().FindAll(".kh-now-playing__cut")[1].Click();

        _plans.Received(1).SetCutAsync(_media.Id, 1, false);
    }

    [Fact]
    public void AKeptPart_ShowsDottedAndCutsAgainWhenClicked()
    {
        var kept = WarPigs with { Cuts = [WarPigs.Cuts[0] with { On = false }, WarPigs.Cuts[1]] };
        _plans.Read(_media.Id).Returns(kept);
        _shortPlayback.Set(_media.Id, kept.Timeline());

        var mark = Render<NowPlayingPanel>().FindAll(".kh-now-playing__cut")[0];
        Assert.Contains("kh-now-playing__cut--kept", mark.ClassName);

        mark.Click();
        _plans.Received(1).SetCutAsync(_media.Id, 0, true);
    }

    /// <summary>Behind the playhead there is nothing left to change.</summary>
    [Fact]
    public void AJumpAlreadyPassed_IsFaintAndDoesNothing()
    {
        _playback.Position.Returns(TimeSpan.FromSeconds(100));   // past the first jump (59 s in)

        var mark = Render<NowPlayingPanel>().FindAll(".kh-now-playing__cut")[0];
        mark.Click();

        Assert.Contains("kh-now-playing__cut--passed", mark.ClassName);
        _plans.DidNotReceive().SetCutAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<bool>());
    }

    [Fact]
    public void ASongInFull_HasNoMarks()
    {
        _shortPlayback.Set(null, null);

        Assert.Empty(Render<NowPlayingPanel>().FindAll(".kh-now-playing__cut"));
    }
}
