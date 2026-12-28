using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Visualizations;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>While nothing plays, a venue that shows a visualization and names an idle playlist gets one
/// of its entries on the local screen in place of the placeholder image; a song, an ad still or a venue
/// that names none puts things back as they were. A venue may instead show the placeholder image or a
/// blank screen.</summary>
public class LocalScreenIdleVisualizationTests
{
    private static readonly Guid IdlePlaylistId = Guid.NewGuid();
    private static readonly Guid SongPlaylistId = Guid.NewGuid();
    private static readonly Guid PlaceholderId = Guid.NewGuid();

    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue.VenueSettings _settings = new()
    {
        IdleScreen = IdleScreen.Visualization,
        IdleVisualisationPlaylistId = IdlePlaylistId,
        VisualisationPlaylistId = SongPlaylistId,
        BrandingImageMediaId = PlaceholderId,
    };
    private readonly IVisualizationPlaylistRepository _playlists = Substitute.For<IVisualizationPlaylistRepository>();
    private readonly IVisualiserPresetService _presets = Substitute.For<IVisualiserPresetService>();
    private readonly IOptionsMonitor<HlsMediaStreamService.ServiceOptions> _streamOptions = Substitute.For<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>();
    private readonly ISongLevelsService _levels = Substitute.For<ISongLevelsService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ITimedLyricsService _timedLyrics = Substitute.For<ITimedLyricsService>();
    private readonly IMediaService _library = Substitute.For<IMediaService>();
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private VisualisationPlaylist _idle = new()
    {
        Id = IdlePlaylistId,
        Name = "Lobby",
        Entries =
        [
            new() { PresetName = "Idle A", Brightness = 80 },
            new() { PresetName = "Idle B" },
        ],
    };
    private readonly VisualisationPlaylist _songs = new()
    {
        Id = SongPlaylistId,
        Name = "Night",
        Entries = [new() { PresetName = "Song look" }],
    };

    private static readonly DisplayLoad Stems = new() { Stems = [new(0, AudioTrackRole.Music, "http://host/m.ogg", 100)] };

    public LocalScreenIdleVisualizationTests()
    {
        _venues.ReadSelectedVenueAsync().Returns(_ => new Venue { Name = "The Bar", Settings = _settings });
        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
        _playlists.ReadWithEntriesAsync(IdlePlaylistId).Returns(_ => _idle);
        _playlists.ReadAsync(IdlePlaylistId).Returns(_ => _idle);
        _playlists.ReadWithEntriesAsync(SongPlaylistId).Returns(_ => _songs);
        _playlists.ReadAsync(SongPlaylistId).Returns(_ => _songs);
        _presets.ReadAll().Returns([]);
        _streamOptions.CurrentValue.Returns(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://host:5251/" });
        _library.ReadAsync(PlaceholderId).Returns(new Media { Id = PlaceholderId, Title = "Card", FilePath = "/card.png", Format = "PNG" });
        _streams.BuildImageUrl(Arg.Any<Guid>()).Returns(call => $"http://host/media/image/{call.Arg<Guid>()}");
        _levels.Begin(Arg.Any<IReadOnlyList<SongLevelsInput>>()).Returns("http://host/media/levels/1");
    }

    private LocalScreenDisplayProvider Provider()
        => new(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], _broker, _venues,
            services: new ServiceCollection()
                .AddSingleton(_playback)
                .AddSingleton(_timedLyrics)
                .AddSingleton(_levels)
                .AddSingleton(_library)
                .AddSingleton(_streams)
                .AddSingleton<IVisualisationPlaylistService>(new VisualizationPlaylistService(
                    NullLogger<VisualizationPlaylistService>.Instance, _playlists, _broker, new Random(1)))
                .AddSingleton(_presets)
                .AddSingleton(_streamOptions)
                .BuildServiceProvider(),
            redrawSettle: TimeSpan.Zero);

    // --- Given nothing plays ---

    [Fact]
    public async Task GoingIdle_WithAnIdlePlaylist_SendsItsVisualizerThenAClear_AndNoPicture()
    {
        using var provider = Provider();

        await GoIdleAsync();

        var idle = Assert.Single(Visualizers());
        Assert.Equal((true, true, "Idle A", 80, (string?)null), (idle.Enabled, idle.Idle, idle.PresetName, idle.Brightness, idle.LevelsUrl));
        var picture = Pictures();
        Assert.IsType<SetVisualizerCommand>(picture[0]);
        Assert.False(Assert.IsType<HideImageCommand>(picture[1]).ForSong);
        Assert.Empty(Commands().OfType<ShowImageCommand>());
    }

    [Fact]
    public async Task GoingIdle_WithNoIdlePlaylist_KeepsThePlaceholderImage()
    {
        _settings.IdleVisualisationPlaylistId = null;
        using var provider = Provider();

        await GoIdleAsync();

        Assert.False(Assert.Single(Visualizers()).Enabled);
        Assert.Equal($"http://host/media/image/{PlaceholderId}", Assert.Single(Commands().OfType<ShowImageCommand>()).Url);
    }

    public static TheoryData<string> PlaylistsWithNothingToDraw() => ["empty", "videos only", "gone"];

    [Theory]
    [MemberData(nameof(PlaylistsWithNothingToDraw))]
    public async Task GoingIdle_AnIdlePlaylistWithNothingToDraw_ShowsThePlaceholderImage(string playlist)
    {
        _idle = playlist switch
        {
            "empty" => new VisualisationPlaylist { Id = IdlePlaylistId, Name = "Lobby" },
            "videos only" => new VisualisationPlaylist { Id = IdlePlaylistId, Name = "Lobby", Entries = [Video(), Video()] },
            _ => null!,
        };
        using var provider = Provider();

        await GoIdleAsync();

        Assert.DoesNotContain(Visualizers(), command => command.Enabled);
        Assert.Single(Commands().OfType<ShowImageCommand>());
    }

    [Fact]
    public async Task GoingIdle_PassesOverAVideoEntry_ToTheNextItCanDraw()
    {
        _idle.Entries.Insert(0, Video());
        using var provider = Provider();

        await GoIdleAsync();

        Assert.Equal("Idle A", Assert.Single(Visualizers()).PresetName);
    }

    // --- Given the venue's choice for while nothing plays ---

    [Fact]
    public async Task GoingIdle_PlaceholderImageChosen_IgnoresASetIdlePlaylist()
    {
        _settings.IdleScreen = IdleScreen.PlaceholderImage;
        using var provider = Provider();

        await GoIdleAsync();

        Assert.False(Assert.Single(Visualizers()).Enabled);
        Assert.Equal($"http://host/media/image/{PlaceholderId}", Assert.Single(Commands().OfType<ShowImageCommand>()).Url);
    }

    [Fact]
    public async Task GoingIdle_BlankChosen_SendsTheVisualizerOffAndABlank_AndNoPicture()
    {
        _settings.IdleScreen = IdleScreen.Blank;
        using var provider = Provider();

        await GoIdleAsync();

        Assert.False(Assert.Single(Visualizers()).Enabled);
        Assert.True(Assert.Single(Commands().OfType<HideImageCommand>()).Blank);
        Assert.Empty(Commands().OfType<ShowImageCommand>());
    }

    /// <summary>Taken down first, the visualization would leave the placeholder text up until the blank came.</summary>
    [Fact]
    public async Task SelectedVenueChanged_BlankChosenOverTheIdleVisualization_SendsTheBlankBeforeTakingItDown()
    {
        using var provider = Provider();
        await GoIdleAsync();
        _screenServer.ClearReceivedCalls();

        _settings.IdleScreen = IdleScreen.Blank;
        _broker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitUntilAsync(() => Pictures().Count >= 2));
        Assert.Collection(Pictures(),
            blank => Assert.True(Assert.IsType<HideImageCommand>(blank).Blank),
            off => Assert.False(Assert.IsType<SetVisualizerCommand>(off).Enabled));
    }

    /// <summary>A page reloaded mid-ad learns of the blank from the ad itself: a hide ahead of it would clear
    /// a page still drawing the ad, and the venue's card would come up at the ad's end.</summary>
    [Fact]
    public async Task ScreenConnected_MidAdStill_BlankChosen_SendsOnlyTheAd_CarryingTheBlank()
    {
        _settings.IdleScreen = IdleScreen.Blank;
        _playback.CurrentProgram.Returns(new PlaybackProgram.AdStill("http://host/media/image/ad", ImageScaling.Fit));
        using var provider = Provider();

        RaiseConnected();

        Assert.True(await WaitUntilAsync(() => Commands().OfType<ShowImageCommand>().Any(show => show.IsAd)));
        Assert.True(Assert.Single(Commands().OfType<ShowImageCommand>()).Blank);
        Assert.Empty(Commands().OfType<HideImageCommand>());
    }

    [Fact]
    public async Task ScreenConnected_MidAdStill_PlaceholderImageChosen_SendsTheCardAndAnAdCarryingNoBlank()
    {
        _settings.IdleScreen = IdleScreen.PlaceholderImage;
        _playback.CurrentProgram.Returns(new PlaybackProgram.AdStill("http://host/media/image/ad", ImageScaling.Fit));
        using var provider = Provider();

        RaiseConnected();

        Assert.True(await WaitUntilAsync(() => Commands().OfType<ShowImageCommand>().Any(show => show.IsAd)));
        Assert.Collection(Commands().OfType<ShowImageCommand>(),
            card => Assert.False(card.IsAd || card.Blank),
            ad => Assert.False(ad.Blank));
    }

    // --- Given the venue or its playlist changes while idle ---

    [Fact]
    public async Task SelectedVenueChanged_IdlePlaylistPickedWhileIdle_DrawsIt()
    {
        _settings.IdleVisualisationPlaylistId = null;
        using var provider = Provider();
        await GoIdleAsync();

        _settings.IdleVisualisationPlaylistId = IdlePlaylistId;
        _broker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitUntilAsync(() => Visualizers().Any(command => command.Idle)));
        Assert.Equal("Idle A", Visualizers().Last().PresetName);
    }

    [Fact]
    public async Task SelectedVenueChanged_IdlePlaylistClearedWhileIdle_PutsThePlaceholderImageBack()
    {
        using var provider = Provider();
        await GoIdleAsync();

        _settings.IdleVisualisationPlaylistId = null;
        _broker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitUntilAsync(() => Commands().OfType<ShowImageCommand>().Any()));
        Assert.False(Visualizers().Last().Enabled);
    }

    [Fact]
    public async Task SelectedVenueChanged_WhileIdle_DrawsTheSameEntryAgain()
    {
        using var provider = Provider();
        await GoIdleAsync();

        _broker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitUntilAsync(() => Visualizers().Count == 2));
        Assert.Equal("Idle A", Visualizers().Last().PresetName);
    }

    [Fact]
    public async Task VisualisationPlaylistsChanged_WhileIdle_SendsTheEntrysNewSettings()
    {
        using var provider = Provider();
        await GoIdleAsync();

        _idle.Entries[0].Brightness = 140;
        _broker.Announce(new VisualisationPlaylistsChanged());

        Assert.True(await WaitUntilAsync(() => Visualizers().Count == 2));
        Assert.Equal(("Idle A", 140, true), (Visualizers().Last().PresetName, Visualizers().Last().Brightness, Visualizers().Last().Idle));
    }

    [Fact]
    public async Task ScreenConnected_WhileIdle_DrawsTheIdleVisualizationAgain()
    {
        using var provider = Provider();
        await GoIdleAsync();
        _screenServer.ClearReceivedCalls();

        RaiseConnected();

        Assert.True(await WaitUntilAsync(() => Visualizers().Any()));
        Assert.Equal((true, "Idle A"), (Visualizers().Last().Idle, Visualizers().Last().PresetName));
        Assert.Empty(Commands().OfType<ShowImageCommand>());
    }

    // --- Given something takes the screen ---

    [Fact]
    public async Task LoadAsync_ASongDrawingItsOwn_ReplacesTheIdleVisualization()
    {
        using var provider = Provider();
        await GoIdleAsync();

        Playing("/songs/africa.song", words: true);
        await provider.LoadAsync(Stems);

        var last = Visualizers().Last();
        Assert.Equal((true, false, "Song look"), (last.Enabled, last.Idle, last.PresetName));
    }

    [Fact]
    public async Task LoadAsync_ASongDrawingNone_TakesTheIdleVisualizationDown()
    {
        using var provider = Provider();
        await GoIdleAsync();

        Playing("/songs/africa.song", words: false);
        await provider.LoadAsync(Stems);

        var last = Visualizers().Last();
        Assert.Equal((false, false), (last.Enabled, last.Idle));
        Assert.Contains(Commands().OfType<HideImageCommand>(), hide => hide.ForSong);
    }

    [Fact]
    public async Task GoingIdleAgain_AfterASong_TakesTheIdlePlaylistsNextEntry()
    {
        using var provider = Provider();
        await GoIdleAsync();
        Playing("/songs/africa.song", words: false);
        await provider.LoadAsync(Stems);

        await GoIdleAsync();

        Assert.Equal("Idle B", Visualizers().Last(command => command.Idle).PresetName);
    }

    [Fact]
    public async Task AnAdStill_CoversTheIdleVisualization()
    {
        using var provider = Provider();
        await GoIdleAsync();

        _playback.CurrentProgram.Returns(new PlaybackProgram.AdStill("http://host/media/image/ad", ImageScaling.Fit));
        await _broker.PublishAsync(new PlaybackChanged());

        Assert.True(await WaitUntilAsync(() => Commands().OfType<ShowImageCommand>().Any(show => show.IsAd)));
        Assert.False(Visualizers().Last().Enabled);
    }

    [Fact]
    public async Task GoingIdleAgain_AfterAnAdStill_TakesTheIdlePlaylistsNextEntry()
    {
        using var provider = Provider();
        await GoIdleAsync();
        _playback.CurrentProgram.Returns(new PlaybackProgram.AdStill("http://host/media/image/ad", ImageScaling.Fit));
        await _broker.PublishAsync(new PlaybackChanged());
        Assert.True(await WaitUntilAsync(() => Commands().OfType<ShowImageCommand>().Any(show => show.IsAd)));

        await GoIdleAsync();

        Assert.Equal("Idle B", Visualizers().Last(command => command.Idle).PresetName);
    }

    // --- Given the "Up next" card ---

    [Fact]
    public async Task NextSingerCard_UpAndDownWhileIdle_NeverPutsThePlaceholderImageOverTheIdleVisualization()
    {
        using var provider = Provider();
        await GoIdleAsync();

        await _broker.PublishAsync(new NextSingerAnnounced(new NextSingerCard { Singer = "Ada", Song = "Today" }));
        await _broker.PublishAsync(new NextSingerWithdrawn());

        Assert.Empty(Commands().OfType<ShowImageCommand>());
        Assert.All(Visualizers(), command => Assert.True(command.Enabled && command.Idle));
    }

    private static VisualisationEntry Video()
        => new() { PresetSource = VisualiserPresetSource.Video, PresetName = "", VideoMediaId = Guid.NewGuid() };

    /// <summary>The program moves to idle, as at the end of a song, and its picture is drawn.</summary>
    private async Task GoIdleAsync()
    {
        var before = Pictures().Count;
        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
        await _broker.PublishAsync(new PlaybackChanged());
        Assert.True(await WaitUntilAsync(() => Pictures().Count >= before + 2));
    }

    private void Playing(string path, bool words)
    {
        _timedLyrics.GetTimedLyricsAsync(path, Arg.Any<CancellationToken>()).Returns(!words ? null : new TimedLyrics
        {
            DurationSeconds = 90,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages = [new LyricPage { ShowFromSeconds = 1, ShowUntilSeconds = 5 }],
        });
        _playback.CurrentProgram.Returns(new PlaybackProgram.Playing(new Media { Title = "Africa", FilePath = path }, new Performance()));
    }

    private void RaiseConnected()
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns(LocalScreenDisplayProvider.LocalScreenId);
        connection.ConnectionId.Returns("conn-a");
        _screenServer.ScreenConnected += Raise.EventWith(_screenServer, new ScreenConnectionEventArgs { Connection = connection });
    }

    private List<IScreenCommand> Commands()
        => [.. _screenServer.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
            .Select(call => call.GetArguments()[0])
            .OfType<IScreenCommand>()];

    private List<SetVisualizerCommand> Visualizers() => [.. Commands().OfType<SetVisualizerCommand>()];

    /// <summary>What decides the picture, in the order sent: visualizers and stills.</summary>
    private List<IScreenCommand> Pictures()
        => [.. Commands().Where(command => command is SetVisualizerCommand or ShowImageCommand or HideImageCommand)];

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++) await Task.Delay(10);
        return condition();
    }
}
