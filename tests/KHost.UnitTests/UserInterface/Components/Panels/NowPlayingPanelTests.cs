using Microsoft.Extensions.Logging.Abstractions;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services.Messaging;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components.Web;

namespace KHost.UnitTests.UserInterface.Components.Panels;

public class NowPlayingPanelTests : BunitContext
{
    private const string ArtistSelector = ".kh-now-playing__artist";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly ITimedLyricsService _lyrics = Substitute.For<ITimedLyricsService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private AppSettings _settings = new();

    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly KHost.Domain.Services.Playback.ICurrentAd _currentAd = Substitute.For<KHost.Domain.Services.Playback.ICurrentAd>();

    public NowPlayingPanelTests()
    {
        this.AddKHostTestDefaults(broker: _broker, dialogs: _dialogs);

        _playback.State.Returns(PlaybackState.Playing);
        _playback.Position.Returns(TimeSpan.Zero);

        // The header hosts SongControls, which reads the control shape from the machine settings;
        // without one registered every render of this panel throws.
        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(_ => _settings);

        // The panel reads the venue's say on whether a name queued with a song is honoured.

        _venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Services.AddSingleton(_venues);

        Services.AddSingleton(_playback);
        Services.AddSingleton(_currentAd);

        Services.AddSingleton(Substitute.For<INextSingerCardService>());

        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<ISingerQueueService>());
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(_lyrics);

        // The break music controls ride this panel's header, so their services have to resolve
        // even in tests that only care about the song; naming no provider keeps the bar out of scope.
        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(Substitute.For<IAdService>());
    }

    /// <summary>The panel is built again on every return to the dashboard; the seek bar's script
    /// must not stay pinned in the page for the rest of the night.</summary>
    [Fact]
    public async Task TheSeekBarsScript_IsReleased_WhenThePanelGoes()
    {
        var js = new ModuleRecordingJSRuntime();
        Services.AddSingleton<IJSRuntime>(js);
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        _playback.CurrentMedia.Returns(new Media { Title = "Today", FilePath = "/media/today.mp4", Duration = TimeSpan.FromMinutes(3) });
        var cut = Render<NowPlayingPanel>();
        await cut.Find(".kh-now-playing__progress-track--seekable").ClickAsync(new MouseEventArgs { ClientX = 10 });
        Assert.NotEmpty(js.Modules);

        await DisposeComponentsAsync();

        Assert.All(js.Modules, module => Assert.Equal(1, module.Disposals));
    }

    // An ad is nobody's turn, so it has no performance; the panel read "No song loaded" over it.
    [Fact]
    public void WhileAnAdPlays_SaysSoAndNamesIt()
    {
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns(new Media { Title = "Happy Hour", FilePath = "/media/spot.mp4" });
        _currentAd.Title.Returns("Happy Hour");

        var text = Render<NowPlayingPanel>().Find(".kh-now-playing__empty-text").TextContent;

        Assert.Contains("Ad playing: Happy Hour", text);
        Assert.DoesNotContain("No song loaded", text);
    }

    // A voiceover-only ad loads no media on the main channel, so CurrentMedia is null; the name
    // comes from the ad itself.
    [Fact]
    public void WhileASoundOnlyAdPlays_SaysSoAndNamesIt()
    {
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentMedia.Returns((Media?)null);
        _currentAd.Title.Returns("Voiceover");

        var text = Render<NowPlayingPanel>().Find(".kh-now-playing__empty-text").TextContent;

        Assert.Equal("Ad playing: Voiceover", text.Trim());
    }

    [Fact]
    public void WhileAnAdWithNoNamePlays_SaysAnAdIsPlaying()
    {
        _playback.IsPlayingAd.Returns(true);
        _currentAd.Title.Returns("");

        var text = Render<NowPlayingPanel>().Find(".kh-now-playing__empty-text").TextContent;

        Assert.Equal("Ad playing", text.Trim());
    }

    [Fact]
    public void WithNothingLoaded_SaysNoSongIsLoaded()
        => Assert.Contains("No song loaded", Render<NowPlayingPanel>().Find(".kh-now-playing__empty-text").TextContent);

    /// <summary>Sharing the title row read as unrelated loose parts beside the single dropdown.</summary>
    [Fact]
    public void BreakMusicControls_RenderInABandOfTheirOwn()
    {
        _breakMusic.ActiveProvider.Returns(Substitute.For<IBreakMusicProvider>());

        Load(Performance(), MediaWithArtist("Toto", "Africa"));

        var cut = Render<NowPlayingPanel>();

        Assert.NotEmpty(cut.FindAll(".kh-break-music-bar .kh-break-music-bar__controls button"));
    }

    [Fact]
    public void BreakMusicControls_AreNotInTheHeader()
    {
        _breakMusic.ActiveProvider.Returns(Substitute.For<IBreakMusicProvider>());

        Load(Performance(), MediaWithArtist("Toto", "Africa"));

        var cut = Render<NowPlayingPanel>();

        // The band is a sibling of the header, not inside it: the panel reserves height for one
        // there, and a bar back on the title row would take that room from the song instead.
        Assert.Single(cut.FindAll(".kh-break-music-bar"));
        Assert.Empty(cut.FindAll(".kh-card__header .kh-break-music-bar"));
    }

    [Fact]
    public void ArtistRenders_WhenTheMediaHasOne()
    {
        Load(Performance(), MediaWithArtist("Toto", "Africa"));

        var cut = Render<NowPlayingPanel>();

        Assert.Equal("Toto", cut.Find(ArtistSelector).TextContent);
    }

    [Fact]
    public void ArtistElementIsAbsent_WhenTheMediaHasNoArtist()
    {
        Load(Performance(), MediaWithArtist("", "Africa"));

        var cut = Render<NowPlayingPanel>();

        Assert.Empty(cut.FindAll(ArtistSelector));
    }

    [Fact]
    public void Lanes_TimedLyrics_DrawOneRectPerSungStretchInItsSingersColor()
    {
        var media = Song("duet.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();

        var spans = cut.FindAll(".kh-now-playing__lanes--by-voice .kh-now-playing__lane-span");
        Assert.Equal(["#0080FF", "#0080FF", "#11A800"], spans.Select(span => span.GetAttribute("fill")));
        Assert.Equal(["25%", "75%", "50%"], spans.Select(span => span.GetAttribute("x")));
        Assert.Contains("kh-now-playing__progress-track--many-lanes", cut.Find(".kh-now-playing__progress-track").ClassName);
        Assert.Single(cut.FindAll(".kh-now-playing__played"));
    }

    /// <summary>Color-blind friendly lyrics move the singers' colors mid-song, and the lanes are
    /// drawn in them.</summary>
    [Fact]
    public void Lanes_TheLyricAdjustmentsChange_RedrawInTheNewColors()
    {
        var media = Song("duet.mp4");
        var moved = Duet() with { Pages = [.. Duet().Pages.Select(page => page with { Active = new LyricColor(0xFF, 0x00, 0x00) })] };
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(Duet(), moved);
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();
        _broker.Announce(new TimedLyricsSettingsChanged());

        cut.WaitForAssertion(() => Assert.All(
            cut.FindAll(".kh-now-playing__lanes--by-voice .kh-now-playing__lane-span"),
            span => Assert.Equal("#FF0000", span.GetAttribute("fill"))));
    }

    /// <summary>Just left of the key-and-tempo trigger, and there before any song is: it is a
    /// setting for the night, not for one song.</summary>
    [Fact]
    public void Header_OffersTheColorBlindToggle_ThenTheSoundBoard_LeftOfTheSongControls_WithNoSongLoaded()
    {
        // The toggle saves on the venue, so it needs one; a song it does not.
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar" });
        var cut = Render<NowPlayingPanel>();

        var soundBoard = cut.Find(".kh-card__header button[aria-label='Color-blind friendly lyrics'] + button[aria-label='Sound Board']");
        Assert.False(soundBoard.PreviousElementSibling!.HasAttribute("disabled"));
        Assert.Contains("kh-song-controls", soundBoard.NextElementSibling!.ClassName);
    }

    [Fact]
    public void SoundBoardButton_OpensTheSoundBoard()
    {
        var cut = Render<NowPlayingPanel>();

        cut.Find(".kh-card__header button[aria-label='Sound Board']").Click();

        _dialogs.Received(1).ShowSoundBoardAsync();
    }

    /// <summary>A lane the song gave no color must not carry an empty fill attribute, which would
    /// paint it black over the theme's color.</summary>
    [Fact]
    public void Lanes_ALaneWithNoColor_TakesTheThemeClassAndNoFill()
    {
        var media = Song("plain.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>())
            .Returns(Lyrics(new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 240, Lines = [Line(60, 120)] }));
        Load(Performance(), media);

        var span = Render<NowPlayingPanel>().Find(".kh-now-playing__lanes--by-voice .kh-now-playing__lane-span");

        Assert.Null(span.GetAttribute("fill"));
        Assert.Contains("kh-now-playing__lane-span--themed", span.ClassName);
    }

    /// <summary>The bar still seeks without its lanes, but the log says why they are missing.</summary>
    [Fact]
    public void Lanes_AFailedRead_IsLoggedWithItsCause()
    {
        var logs = this.RecordLogs();
        var failure = new IOException("the words file is locked");
        var media = Song("locked.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(Task.FromException<TimedLyrics?>(failure));
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();

        cut.WaitForAssertion(() => Assert.Contains(logs.For(failure), entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning), TimeSpan.FromSeconds(5));
        Assert.Empty(cut.FindAll(".kh-now-playing__lane-span"));
    }

    [Fact]
    public void Lanes_PlayedWash_CoversTheSongUpToThePlayhead()
    {
        var media = Song("duet.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        _playback.Position.Returns(TimeSpan.FromSeconds(60));
        Load(Performance(), media);

        var played = Render<NowPlayingPanel>().Find(".kh-now-playing__played");

        Assert.Equal("25%", played.GetAttribute("width"));
    }

    /// <summary>A song with no timing keeps today's bar: no lanes, no wash, and the fill still
    /// draws the progress itself.</summary>
    [Fact]
    public void Lanes_NoTimedLyrics_KeepThePlainBar()
    {
        var media = Song("plain.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();

        Assert.Empty(cut.FindAll("svg.kh-now-playing__lanes"));
        Assert.Equal(
            ["kh-now-playing__progress-track", "kh-now-playing__progress-track--seekable"],
            cut.Find(".kh-now-playing__progress-track").ClassList);
        Assert.DoesNotContain("kh-now-playing__progress-fill--over-lanes", cut.Find(".kh-now-playing__progress-fill").ClassName);
    }

    /// <summary>The playhead ticks twice a second for the whole night; reading the song's timing on
    /// each would reopen its container every time.</summary>
    [Fact]
    public void Lanes_PositionTicks_ReadTheLyricsOncePerSong()
    {
        var media = Song("duet.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();

        for (var tick = 0; tick < 5; tick++)
            _playback.PositionChanged += Raise.Event();
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => _lyrics.Received(1).GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()));
        Assert.Equal(3, cut.FindAll(".kh-now-playing__lanes--by-voice .kh-now-playing__lane-span").Count);
    }

    /// <summary>The lanes are one rect per sung stretch; a tick moves only the playhead's wash.</summary>
    [Fact]
    public void Lanes_PositionTicks_MoveTheWash_WithoutRedrawingTheLanes()
    {
        var media = Song("duet.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();
        var lanes = cut.FindComponent<LyricLaneTrack>();
        var lanesBefore = lanes.RenderCount;
        var panelBefore = cut.RenderCount;

        _playback.Position.Returns(TimeSpan.FromSeconds(60));
        for (var tick = 0; tick < 3; tick++)
            _playback.PositionChanged += Raise.Event();

        cut.WaitForAssertion(() => Assert.Equal("25%", cut.Find(".kh-now-playing__played").GetAttribute("width")));
        Assert.True(cut.RenderCount > panelBefore);
        Assert.Equal(lanesBefore, lanes.RenderCount);
    }

    [Fact]
    public void Lanes_TheNextSong_DrawsItsOwnLanes()
    {
        var first = Song("duet.mp4");
        var second = Song("solo.mp4");
        _lyrics.GetTimedLyricsAsync(first.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        _lyrics.GetTimedLyricsAsync(second.FilePath, Arg.Any<CancellationToken>())
            .Returns(Lyrics(new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 240, Voice = "solo", Lines = [Line(120, 180)] }));
        Load(Performance(), first);
        var cut = Render<NowPlayingPanel>();

        Load(Performance(), second);
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => Assert.Equal(
            ["50%"], cut.FindAll(".kh-now-playing__lanes--by-voice .kh-now-playing__lane-span").Select(span => span.GetAttribute("x"))));
    }

    /// <summary>The offset moves only words KHost draws, so the control is offered only for a song that has them.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void LyricsOffset_ShownOnlyWhenTurnedOnAndTheSongHasTimedWords(bool turnedOn, bool timedWords, bool shown)
    {
        // The offset is the selected venue's, so the control needs one.
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar" });
        _settings = new AppSettings { ShowLyricsOffsetControl = turnedOn };
        var media = Song("song.mp4");
        _lyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(timedWords ? Duet() : null);
        Load(Performance(), media);

        var cut = Render<NowPlayingPanel>();

        cut.WaitForAssertion(() => Assert.Equal(shown, cut.FindAll(".kh-lyrics-offset").Count == 1));
    }

    [Fact]
    public void LyricsOffset_TheNextSongHasNoTimedWords_TakesTheControlDown()
    {
        // The offset is the selected venue's, so the control needs one.
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar" });
        _settings = new AppSettings { ShowLyricsOffsetControl = true };
        var first = Song("duet.mp4");
        var second = Song("song.cdg");
        _lyrics.GetTimedLyricsAsync(first.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        _lyrics.GetTimedLyricsAsync(second.FilePath, Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        Load(Performance(), first);
        var cut = Render<NowPlayingPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".kh-lyrics-offset")));

        Load(Performance(), second);
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".kh-lyrics-offset")));
    }

    /// <summary>A read that fails says nothing about the new song, so the last song's answer must not stand.</summary>
    [Fact]
    public void LyricsOffset_TheNextSongsWordsCannotBeRead_TakesTheControlDown()
    {
        // The offset is the selected venue's, so the control needs one.
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar" });
        _settings = new AppSettings { ShowLyricsOffsetControl = true };
        var first = Song("duet.mp4");
        var second = Song("broken.mp4");
        _lyrics.GetTimedLyricsAsync(first.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        _lyrics.GetTimedLyricsAsync(second.FilePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<TimedLyrics?>(new InvalidOperationException("unreadable")));
        Load(Performance(), first);
        var cut = Render<NowPlayingPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".kh-lyrics-offset")));

        Load(Performance(), second);
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".kh-lyrics-offset")));
    }

    [Fact]
    public void Lanes_TheNextSong_ReadsItsOwnLyrics()
    {
        var first = Song("duet.mp4");
        var second = Song("solo.mp4");
        _lyrics.GetTimedLyricsAsync(first.FilePath, Arg.Any<CancellationToken>()).Returns(Duet());
        _lyrics.GetTimedLyricsAsync(second.FilePath, Arg.Any<CancellationToken>())
            .Returns(Lyrics(new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 240, Voice = "solo", Lines = [Line(0, 10)] }));
        Load(Performance(), first);

        var cut = Render<NowPlayingPanel>();

        Load(Performance(), second);
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".kh-now-playing__lanes--by-voice .kh-now-playing__lane-span")));
    }

    /// <summary>A slow read for a song that has already been replaced must not paint its lanes over
    /// the song now playing.</summary>
    [Fact]
    public async Task Lanes_AReadThatFinishesAfterTheSongChanged_IsDiscarded()
    {
        var first = Song("duet.mp4");
        var second = Song("plain.mp4");
        var slow = new TaskCompletionSource<TimedLyrics?>();
        _lyrics.GetTimedLyricsAsync(first.FilePath, Arg.Any<CancellationToken>()).Returns(slow.Task);
        _lyrics.GetTimedLyricsAsync(second.FilePath, Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        Load(Performance(), first);

        var cut = Render<NowPlayingPanel>();

        Load(Performance(), second);
        _broker.Announce(new PlaybackChanged());
        cut.WaitForAssertion(() => _lyrics.Received(1).GetTimedLyricsAsync(second.FilePath, Arg.Any<CancellationToken>()));

        await cut.InvokeAsync(() => slow.SetResult(Duet()));
        // Lets the resumed read run to its end before looking.
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll("svg.kh-now-playing__lanes"));
    }

    private static Media Song(string path) => new()
    {
        FilePath = path,
        Title = "Daddy Cool",
        Duration = TimeSpan.FromSeconds(240),
    };

    /// <summary>Two singers, the first heard twice with a long break between.</summary>
    private static TimedLyrics Duet() => Lyrics(
        new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 240, Voice = "♂", Active = new(0x00, 0x80, 0xFF), Lines = [Line(60, 90)] },
        new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 240, Voice = "♀", Active = new(0x11, 0xA8, 0x00), Lines = [Line(120, 150)] },
        new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 240, Voice = "♂", Active = new(0x00, 0x80, 0xFF), Lines = [Line(180, 200)] });

    private static TimedLyrics Lyrics(params LyricPage[] pages) => new()
    {
        DurationSeconds = 240,
        Bounds = new LyricBox(0, 0, 640, 360),
        Pages = pages,
    };

    private static LyricLine Line(double start, double end) => new() { Syllables = [new(start, end, "la")] };

    private void Load(Performance performance, Media media)
    {
        _playback.CurrentPerformance.Returns(performance);
        _playback.CurrentMedia.Returns(media);
    }

    private static Performance Performance() => new() { SingerId = Guid.NewGuid() };

    private static Media MediaWithArtist(string artist, string title) => new()
    {
        FilePath = "song.mp4",
        Title = title,
        Artist = artist,
    };
}
