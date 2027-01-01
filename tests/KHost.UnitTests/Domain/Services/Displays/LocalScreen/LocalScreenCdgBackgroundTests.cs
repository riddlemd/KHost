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

/// <summary>A CD+G at a venue showing its own background behind one: the local screen is told where the
/// disc's bytes are, draws them itself, and gets what a timed-lyric song gets behind its words.</summary>
public class LocalScreenCdgBackgroundTests
{
    private static readonly Guid PlaylistId = Guid.NewGuid();
    private const string StreamUrl = "http://host:5251/media/s1/stream.m3u8";
    private const string GraphicsUrl = "http://host:5251/media/s1/karaoke.cdg";

    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue.VenueSettings _settings = new() { VisualisationPlaylistId = PlaylistId, CdgBackground = CdgBackground.ShowVenue };
    private readonly IVisualizationPlaylistRepository _playlists = Substitute.For<IVisualizationPlaylistRepository>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ITimedLyricsService _timedLyrics = Substitute.For<ITimedLyricsService>();
    private readonly ISourcePictureProbe _probe = Substitute.For<ISourcePictureProbe>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IDrawnGraphicsStreamService _drawn = Substitute.For<IDrawnGraphicsStreamService>();
    private readonly IVisualiserPresetService _presets = Substitute.For<IVisualiserPresetService>();
    private readonly IOptionsMonitor<HlsMediaStreamService.ServiceOptions> _streamOptions = Substitute.For<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>();
    private readonly VisualisationPlaylist _playlist = new()
    {
        Id = PlaylistId,
        Name = "Night",
        Entries = [new() { PresetName = "Rovastar - Oozing Resistance" }, new() { PresetName = "_Mig_049" }],
    };

    private static readonly DisplayLoad Stream = new() { StreamUrl = StreamUrl, StartOffset = TimeSpan.FromSeconds(3), Tempo = 10 };

    public LocalScreenCdgBackgroundTests()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = _settings });
        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
        _playlists.ReadWithEntriesAsync(PlaylistId).Returns(_ => _playlist);
        _playlists.ReadAsync(PlaylistId).Returns(_ => _playlist);
        _presets.ReadAll().Returns([]);
        _streamOptions.CurrentValue.Returns(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://host:5251/" });
        _probe.HasMovingPictureAsync(Arg.Any<string>()).Returns(true);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
    }

    private LocalScreenDisplayProvider Provider(bool drawnGraphics = true)
    {
        var services = new ServiceCollection()
            .AddSingleton(_playback)
            .AddSingleton(_timedLyrics)
            .AddSingleton(_probe)
            .AddSingleton(_performances)
            .AddSingleton(_presets)
            .AddSingleton(_streamOptions)
            .AddSingleton<IVisualisationPlaylistService>(new VisualizationPlaylistService(
                NullLogger<VisualizationPlaylistService>.Instance, _playlists, _broker, new Random(1)));

        if (drawnGraphics) services.AddSingleton(_drawn);

        return new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], _broker, _venues,
            services: services.BuildServiceProvider(), redrawSettle: TimeSpan.Zero);
    }

    /// <summary>A CD+G song playing, the stream opened for the screen to draw it (or not).</summary>
    private PlaybackProgram.Playing PlayingCdg(bool screenDrawsIt, PerformanceBackground? background = null, string path = "/songs/africa.cdg")
    {
        var performance = new Performance { Id = Guid.NewGuid() };
        var song = new PlaybackProgram.Playing(new Media { Title = "Africa", FilePath = path }, performance);
        _performances.ReadAsync(performance.Id).Returns(new Performance { Id = performance.Id, Background = background });
        _playback.CurrentProgram.Returns(song);
        _drawn.GraphicsFor(StreamUrl).Returns(screenDrawsIt ? GraphicsUrl : null);
        return song;
    }

    private List<T> Sent<T>()
        => [.. _screenServer.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
            .Select(call => call.GetArguments()[0])
            .OfType<T>()];

    private static IScreenConnection Screen()
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns("Screen 1");
        connection.ConnectionId.Returns("conn-a");
        return connection;
    }

    // --- the capability ---

    [Fact]
    public void DrawsCdgGraphics_OnlyWhileAScreenIsUpToDrawThem()
    {
        using var provider = Provider();
        Assert.False(provider.DrawsCdgGraphics);

        var screen = Screen();
        _screenServer.ScreenConnected += Raise.EventWith(_screenServer, new ScreenConnectionEventArgs { Connection = screen });
        Assert.True(provider.DrawsCdgGraphics);

        _screenServer.ScreenDisconnected += Raise.EventWith(_screenServer, new ScreenConnectionEventArgs { Connection = screen });
        Assert.False(provider.DrawsCdgGraphics);
    }

    // --- the load ---

    [Fact]
    public void ToCommand_AStreamWithGraphics_CarriesThem()
    {
        var graphics = new ScreenGraphics(ScreenGraphics.CdgKind, GraphicsUrl);

        var command = LocalScreenDisplayProvider.ToCommand(Stream, isGraphicsOnly: true, graphics: graphics);

        Assert.Equal(graphics, command.Graphics);
        Assert.Equal((StreamUrl, TimeSpan.FromSeconds(3), 10), (command.StreamUrl, command.StreamStartOffset, command.Tempo));
    }

    /// <summary>Drawn over a stream's sound, on its clock: a stems-only load has no stream to draw over.</summary>
    [Fact]
    public void ToCommand_StemsAlone_CarryNoGraphics()
    {
        var stems = new DisplayLoad { Stems = [new(0, AudioTrackRole.Music, "http://host/m.ogg", 100)] };

        Assert.Null(LocalScreenDisplayProvider.ToCommand(stems, graphics: new ScreenGraphics(ScreenGraphics.CdgKind, GraphicsUrl)).Graphics);
    }

    [Fact]
    public async Task LoadAsync_ACdgOpenedForTheScreenToDraw_TellsItWhereTheDiscIs()
    {
        PlayingCdg(screenDrawsIt: true);
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        var load = Assert.Single(Sent<LoadMediaCommand>());
        Assert.Equal(new ScreenGraphics("cdg", GraphicsUrl), load.Graphics);
        Assert.Equal(StreamUrl, load.StreamUrl);
    }

    /// <summary>The disc's own background: today's load, the picture in the stream.</summary>
    [Fact]
    public async Task LoadAsync_ACdgOnTheDiscsOwnBackground_SendsNoGraphics()
    {
        PlayingCdg(screenDrawsIt: false);
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        var load = Assert.Single(Sent<LoadMediaCommand>());
        Assert.Null(load.Graphics);
        Assert.True(load.IsGraphicsOnly);
    }

    [Fact]
    public async Task LoadAsync_WithNoStreamServiceToAsk_SendsNoGraphics()
    {
        PlayingCdg(screenDrawsIt: true);
        using var provider = Provider(drawnGraphics: false);

        await provider.LoadAsync(Stream);

        Assert.Null(Assert.Single(Sent<LoadMediaCommand>()).Graphics);
    }

    // --- what shows behind ---

    [Fact]
    public async Task LoadAsync_ACdgTheScreenDraws_GetsTheVenuesPlaylistBehindIt()
    {
        PlayingCdg(screenDrawsIt: true);
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        var visualizer = Sent<SetVisualizerCommand>().Last();
        Assert.True(visualizer.Enabled);
        Assert.Equal("Rovastar - Oozing Resistance", visualizer.PresetName);
    }

    /// <summary>The disc's picture is drawn by the page, never from the stream: nothing to probe for.</summary>
    [Fact]
    public async Task LoadAsync_ACdgTheScreenDraws_IsNotProbedForAPicture()
    {
        PlayingCdg(screenDrawsIt: true);
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        await _probe.DidNotReceiveWithAnyArgs().HasMovingPictureAsync(default!);
    }

    /// <summary>A CD+G on its own background is a picture of its own, as it always was: nothing behind it.</summary>
    [Fact]
    public async Task LoadAsync_ACdgOnTheDiscsOwnBackground_DrawsNothingBehindIt()
    {
        PlayingCdg(screenDrawsIt: false);
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        Assert.False(Sent<SetVisualizerCommand>().Last().Enabled);
    }

    [Fact]
    public async Task LoadAsync_ACdgTheScreenDraws_TheVenueHasNoPlaylist_LeavesBlackBehind()
    {
        _settings.VisualisationPlaylistId = null;
        PlayingCdg(screenDrawsIt: true);
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        Assert.False(Sent<SetVisualizerCommand>().Last().Enabled);
    }

    [Fact]
    public async Task LoadAsync_ACdgTheScreenDraws_APerformanceAskingForBlack_GetsBlack()
    {
        PlayingCdg(screenDrawsIt: true, new PerformanceBackground { Type = PerformanceBackgroundType.Black });
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        Assert.False(Sent<SetVisualizerCommand>().Last().Enabled);
    }

    [Fact]
    public async Task LoadAsync_ACdgTheScreenDraws_APerformancesOwnLook_IsDrawnInThePlaylistsPlace()
    {
        _settings.VisualisationPlaylistId = null;
        PlayingCdg(screenDrawsIt: true, new PerformanceBackground
        {
            Type = PerformanceBackgroundType.Look,
            PresetSource = VisualiserPresetSource.Bundled,
            PresetName = "Flexi - mindblob",
        });
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        var visualizer = Sent<SetVisualizerCommand>().Last();
        Assert.True(visualizer.Enabled);
        Assert.Equal("Flexi - mindblob", visualizer.PresetName);
    }

    /// <summary>A zipped pair is a CD+G too.</summary>
    [Fact]
    public async Task LoadAsync_AZippedCdgTheScreenDraws_GetsTheVenuesPlaylistBehindIt()
    {
        PlayingCdg(screenDrawsIt: true, path: "/songs/africa.zip");
        using var provider = Provider();

        await provider.LoadAsync(Stream);

        Assert.True(Sent<SetVisualizerCommand>().Last().Enabled);
        Assert.NotNull(Assert.Single(Sent<LoadMediaCommand>()).Graphics);
    }
}
