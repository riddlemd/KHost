using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Playback;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using KHost.Domain.Services;
using KHost.Domain.Services.Ads;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services.ShortMode;
using KHost.Domain.Services.NightLog;
using KHost.UnitTests.Domain.Services.NightLog;
using KHost.DataAccess.Models;

namespace KHost.UnitTests.Domain.Services;

public class PlaybackServiceTests : IDisposable
{
    private readonly RecordingLogger _logger = new();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly ISingerQueueService _queueService = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performanceService = Substitute.For<IPerformanceService>();
    private readonly IVenuesService _venuesService = Substitute.For<IVenuesService>();
    // The screens redraw on a real 50 ms settle and read the venue then, so their reads are kept off
    // the playback service's substitute, whose calls the tests count.
    private readonly IVenuesService _screenVenues = Substitute.For<IVenuesService>();

    // The options the last MakeService built, so a test can change a setting mid-song as a save does.
    private PlaybackService.ServiceOptions _options = new();
    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly IMediaStreamService _mediaStreams = Substitute.For<IMediaStreamService>();
    private readonly IDisplayProvider _display = Substitute.For<IDisplayProvider>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService, KHost.Domain.Services.BreakMusic.IYieldsTheBackgroundChannel>();
    private readonly IMediaService _mediaService = Substitute.For<IMediaService>();
    private readonly IAudioTrackService _audioTracks = Substitute.For<IAudioTrackService>();
    private readonly IMediaGateService _mediaGate = Substitute.For<IMediaGateService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly ITimedLyricsService _timedLyrics = Substitute.For<ITimedLyricsService>();
    private readonly IShortModePlans _shortPlans = Substitute.For<IShortModePlans>();
    private readonly ShortPlayback _shortPlayback;

    // Each file's remembered song volume, kept in memory: the real rules over a fake table.
    private readonly Dictionary<Guid, int> _songVolumeRows = [];
    private readonly SongVolumes _songVolumes;

    private readonly StubRenderer _renderer = new();
    // Every service the fixture builds reads this clock, so a test moves time by advancing it.
    private readonly FakeTimeProvider _clock = new();
    private readonly AdGapForecast _adForecast = new();
    private readonly List<Task> _conclusions = [];
    private readonly PlaybackService _service;
    private int _streamsOpened;

    // The selected venue every read returns, so a test changes one of its settings in place and
    // the fade MakeService sets survives it; null is no venue selected.
    private Venue? _venue = new() { Id = Guid.NewGuid(), Name = "Test Venue", Settings = new Venue.VenueSettings() };

    public PlaybackServiceTests()
    {
        _shortPlayback = new ShortPlayback(_broker);

        var songVolumeTable = Substitute.For<IMediaSongVolumeRepository>();
        songVolumeTable.ReadAsync(Arg.Any<Guid>())
            .Returns(call => _songVolumeRows.TryGetValue(call.Arg<Guid>(), out var v) ? v : (int?)null);
        songVolumeTable.SaveAsync(Arg.Any<Guid>(), Arg.Any<int?>()).Returns(call =>
        {
            if (call.ArgAt<int?>(1) is { } v) _songVolumeRows[call.Arg<Guid>()] = v;
            else _songVolumeRows.Remove(call.Arg<Guid>());
            return Task.CompletedTask;
        });
        _songVolumes = new SongVolumes(songVolumeTable);

        // NSubstitute returns string.Empty for unstubbed strings, so "no receiver" must be said.
        _display.ConnectedDeviceId.Returns((string?)null);

        // Nothing is gated by default; a Task wrapping null here would NRE the load's gate check.
        _mediaGate.EvaluateAsync(Arg.Any<MediaAction>(), Arg.Any<Media>(), Arg.Any<CancellationToken>()).Returns(PlaybackGateResult.Ok);

        _venuesService.ReadSelectedVenueAsync().Returns(_ => _venue);
        _screenVenues.ReadSelectedVenueAsync().Returns(_ => _venue);

        // Playback refuses to start with no screen attached, so the default fixture has one.
        ConnectScreens(1);

        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(call => new MediaStreamSession
            {
                Id = $"stream-{Interlocked.Increment(ref _streamsOpened)}",
                SourcePath = call.ArgAt<string>(0),
                PlaylistUrl = $"http://host/media/stream-{_streamsOpened}/stream.m3u8",
                StartOffset = call.ArgAt<TimeSpan>(1),
                Pitch = call.ArgAt<int>(2),
                Tempo = call.ArgAt<int>(3),
            });

        // Zero fade keeps stop synchronous; the fading behaviour has its own tests below.
        _service = MakeService(TimeSpan.Zero);
    }

    /// <summary>The screens as the display they now are, over the same substituted server, so
    /// ConnectScreens still decides whether the song has anywhere to come out.</summary>
    /// <remarks>The provider tracks connections from the server's <em>events</em> rather than
    /// reading them back — a read back deadlocks a Blazor render — so a screen the fixture
    /// connected before this existed has to be replayed into it. This runs while PlaybackService's
    /// own constructor arguments are still being evaluated, so nothing else is subscribed yet.</remarks>
    /// <remarks>It draws the picture from the program of the service it is built for, found
    /// through <paramref name="services"/> once that service exists, as the container does.</remarks>
    private LocalScreenDisplayProvider ScreensAsADisplay(IServiceProvider services)
    {
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance,
            _screenServer,
            [],
            _broker,
            _screenVenues,
            services: services);

        foreach (var screen in _connectedScreens)
            _screenServer.ScreenConnected += Raise.EventWith(
                _screenServer, new ScreenConnectionEventArgs { Connection = screen });

        return provider;
    }

    private IScreenConnection[] _connectedScreens = [];

    private void ConnectScreens(int count)
    {
        var screens = Enumerable.Range(1, count).Select(i =>
        {
            var screen = Substitute.For<IScreenConnection>();
            screen.ScreenId.Returns($"Screen {i}");
            screen.ConnectionId.Returns($"conn-{i}");
            screen.Capabilities.Returns(ScreenCapabilities.None);
            return screen;
        }).ToArray();

        var previous = _connectedScreens;
        _connectedScreens = screens;
        _screenServer.GetConnectedScreensAsync().Returns(_ => ToAsyncEnumerable(screens));

        // Raise what the real server would, so a provider tracking its events ends up agreeing
        // with what this stub reports. Only the delta: re-announcing a screen that never left
        // would have the host sync it again and throw off what the test counted.
        foreach (var gone in previous.Where(p => !screens.Any(s => s.ConnectionId == p.ConnectionId)))
            _screenServer.ScreenDisconnected += Raise.EventWith(
                _screenServer, new ScreenConnectionEventArgs { Connection = gone });

        foreach (var arrived in screens.Where(s => !previous.Any(p => p.ConnectionId == s.ConnectionId)))
            _screenServer.ScreenConnected += Raise.EventWith(
                _screenServer, new ScreenConnectionEventArgs { Connection = arrived });
    }

    private static async IAsyncEnumerable<IScreenConnection> ToAsyncEnumerable(IScreenConnection[] screens)
    {
        foreach (var screen in screens)
            yield return screen;

        await Task.CompletedTask;
    }

    /// <summary>The screens half of whichever service <see cref="MakeService"/> most recently
    /// built, so a test can call <see cref="LocalScreenDisplayProvider.NotifyDisconnectRequested"/>
    /// on the same instance <c>PlaybackService</c> holds.</summary>
    private LocalScreenDisplayProvider? _screensProvider;

    private PlaybackService MakeService(
        TimeSpan stopFadeDuration,
        TimeSpan? pitchSettleDelay = null,
        int defaultBackingVolume = AudioMix.DefaultBackingVolume,
        TimeSpan? retireGrace = null,
        TimeSpan? displayStartTimeout = null,
        TimeProvider? time = null,
        int outroStopSeconds = 0,
        bool crossfadeIntoBreakMusic = false,
        IBreakMusicService? breakMusic = null,
        INightLog? nightLog = null)
    {
        PlaybackService? built = null;

        // Venue settings since they left App Settings; read at each load and on a venue change.
        if (crossfadeIntoBreakMusic)
            VenueCrossfades(true);
        if (_venue is not null)
        {
            _venue.Settings.StopFadeSeconds = stopFadeDuration.TotalSeconds;
            _venue.Settings.DefaultBackingVolume = defaultBackingVolume;
            _venue.Settings.OutroStopSeconds = outroStopSeconds;
        }

        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IPlaybackService)).Returns(_ => built);
        services.GetService(typeof(IMediaService)).Returns(_mediaService);
        services.GetService(typeof(IMediaStreamService)).Returns(_mediaStreams);
        services.GetService(typeof(ITimedLyricsService)).Returns(_timedLyrics);
        services.GetService(typeof(IShortPlayback)).Returns(_shortPlayback);
        services.GetService(typeof(ISongVolumes)).Returns(_songVolumes);

        built = new(
        _logger,
        _queueService,
        _performanceService,
        _venuesService,
        Substitute.For<IAnalyticsService>(),
        _mediaStreams,
        // The real router over the real fallback, so these tests still arrange the stream service
        // they always did and the renderer layer is exercised rather than stubbed past.
        new MediaRendererService(
            NullLogger<MediaRendererService>.Instance,
            [_renderer],
            new StreamingMediaRenderer(_mediaStreams), Substitute.For<IStemMixdown>()),
        [_screensProvider = ScreensAsADisplay(services), _display],
        breakMusic ?? _breakMusic,
        Monitor(_options = new PlaybackService.ServiceOptions
        {
            // The delay exists to collapse a burst of presses; the collapsing has its own test.
            RebuildSettleDelay = pitchSettleDelay ?? TimeSpan.Zero,
            // The grace exists so a consumer can finish reading the old session; the tests assert
            // on what was closed, not on when.
            StreamRetireGrace = retireGrace ?? TimeSpan.Zero,
            // Most tests tick with no display reporting; the wait for one has its own tests.
            DisplayStartTimeout = displayStartTimeout ?? TimeSpan.Zero,
        }),
        _audioTracks,
        _mediaGate,
        _flash,
        _timedLyrics,
        _broker,
        time ?? _clock,
        _shortPlans,
        _shortPlayback,
        _adForecast,
        _songVolumes,
        nightLog);

        // Kept rather than detached, so a test awaits the conclusion instead of sleeping for it.
        built.DeferConclusion = work =>
        {
            var run = Task.Run(work);
            lock (_conclusions) _conclusions.Add(run);
        };

        return built;
    }

    private Task ConclusionsAsync()
    {
        lock (_conclusions) return Task.WhenAll(_conclusions);
    }

    private int ConclusionsDeferred()
    {
        lock (_conclusions) return _conclusions.Count;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>The service reads options per use, so a test's values have to answer every read.</summary>
    private static IOptionsMonitor<T> Monitor<T>(T value) where T : class
    {
        var monitor = Substitute.For<IOptionsMonitor<T>>();
        monitor.CurrentValue.Returns(value);
        return monitor;
    }

    public void Dispose() => _service.Dispose();

    [Fact]
    public void NewService_StartsStopped()
    {
        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
        Assert.Equal(TimeSpan.Zero, _service.Position);
    }

    /// <summary>A load that throws must restore state, or the console wedges with disabled buttons.</summary>
    private void FailTheStreamOpen() => _mediaStreams
        .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
        .Returns<MediaStreamSession>(_ => throw new FileNotFoundException("Media file not found: /gone.cdg"));

    [Fact]
    public async Task LoadAsync_TheStreamWillNotOpen_TellsTheHost()
    {
        var (performance, media) = CreatePerformance();

        FailTheStreamOpen();

        var error = await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        Assert.Equal("KH-STREAM-OPEN", error.ReferenceCode);
    }

    [Fact]
    public async Task LoadAsync_TheStreamWillNotOpen_ClearsTheCurrentPerformance()
    {
        var (performance, media) = CreatePerformance();

        // Named before the failing step, so the clear has something to clear rather than passing
        // on a name that was never resolved.
        ArrangeSinger(performance.SingerId, "Priya");

        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        // Left set, this disables the row's own remove button and every row's play button.
        Assert.Null(_service.CurrentPerformance);
        Assert.Null(_service.CurrentMedia);
        Assert.Null(_service.CurrentSingerName);
    }

    [Fact]
    public async Task LoadAsync_TheStreamWillNotOpen_UnlocksTheTopSlot()
    {
        var (performance, media) = CreatePerformance();

        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        _queueService.Received(1).UnlockTopSlot();
    }

    [Fact]
    public async Task LoadAsync_TheStreamWillNotOpen_BringsBreakMusicBack()
    {
        var (performance, media) = CreatePerformance();

        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        // Suspended on the way in, so a failed load that does not restore it leaves the room silent.
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAsync_TheStreamWillNotOpen_LeavesTheSongQueuedForTheSameSinger()
    {
        var (performance, media) = CreatePerformance();

        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        // Nothing was performed, so the singer keeps their turn and the song stays in the queue.
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task LoadAsync_TheStreamWillNotOpen_RedrawsTheConsole()
    {
        var (performance, media) = CreatePerformance();

        FailTheStreamOpen();

        var raised = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => raised++);

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        // Without this the panels keep rendering the wedged state they were last told about.
        Assert.True(raised > 0, "the console was never told the load was abandoned");
    }

    [Fact]
    public async Task LoadAsync_TheQueueWillNotMoveTheSinger_LeavesNothingLoaded()
    {
        var (performance, media) = CreatePerformance();

        _queueService.MoveUserToStartAsync(Arg.Any<Guid>()).Returns<Task>(_ => throw new IOException("cache write failed"));

        await Assert.ThrowsAsync<IOException>(() => _service.LoadAsync(performance, media));

        // Left set, Play would run the clock over nothing and then dequeue the singer as if sung.
        Assert.Null(_service.CurrentPerformance);
        Assert.Null(_service.CurrentMedia);
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    // The song controls are live as soon as a song is loading, and the first song has no stream
    // open yet to rebuild; a key pressed while it opens must still reach the room.
    [Fact]
    public async Task SetPitchAsync_WhileTheFirstSongIsOpening_RebuildsTheStreamOnceItOpens()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _renderer.Answer = _ => { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); return null; };

        var (performance, media) = CreatePerformance();
        var load = Task.Run(() => _service.LoadAsync(performance, media));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

        await _service.SetPitchAsync(2);
        release.Set();
        await load;

        Assert.True(await WaitForStreamsOpenedAsync(2));
        await _mediaStreams.Received().OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), 2, Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    // A plugin renderer that never answers holds the reload lock; without a deadline every later
    // load, key change and rejoin queues behind it until KHost restarts.
    [Fact]
    public async Task LoadAsync_ARendererThatNeverAnswers_GivesUpAndTheNextLoadStillWorks()
    {
        _renderer.Pending = new TaskCompletionSource<MediaRendition?>().Task;
        var (performance, media) = CreatePerformance();

        var load = _service.LoadAsync(performance, media);
        _clock.Advance(new PlaybackService.ServiceOptions().RenderTimeout + TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<KHostException>(() => load.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("KH-STREAM-OPEN", error.ReferenceCode);

        _renderer.Pending = null;
        var (next, nextMedia) = CreateNextPerformance();
        await _service.LoadAsync(next, nextMedia).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(next, _service.CurrentPerformance);
    }

    /// <summary>A step before the song reaches the screen that never answers (ffprobe on a share that
    /// stopped answering, a plugin's play check, a lyric provider) fails that one song with an error
    /// naming the song and the step, leaves nothing loaded, and the next song still loads and plays.</summary>
    [Theory]
    [InlineData("gate", "the plugin's play check")]
    [InlineData("tracks", "the audio tracks check")]
    [InlineData("lyrics", "the lyrics")]
    [InlineData("plan", "the short version plan")]
    [InlineData("display", "the screen")]
    public async Task LoadAsync_APreLoadStepThatNeverAnswers_FailsThatSongAndTheNextOneStillPlays(string step, string named)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<T> Never<T>() { reached.TrySetResult(); return new TaskCompletionSource<T>().Task; }

        var (performance, media) = step == "plan" ? ShortTurn() : CreatePerformance();
        media.Title = "Total Eclipse";
        switch (step)
        {
            case "gate":
                _mediaGate.EvaluateAsync(Arg.Any<MediaAction>(), Arg.Any<Media>(), Arg.Any<CancellationToken>())
                    .Returns(_ => Never<PlaybackGateResult>());
                break;
            case "tracks":
                _audioTracks.ReadTracksAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                    .Returns(_ => Never<IReadOnlyList<AudioTrack>>());
                break;
            case "lyrics":
                _venue!.Settings.OutroStopSeconds = 3;
                _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                    .Returns(_ => Never<TimedLyrics?>());
                break;
            case "plan":
                _shortPlans.ReadForAsync(Arg.Any<Media>(), Arg.Any<IReadOnlyList<StemSource>>(), Arg.Any<CancellationToken>())
                    .Returns(_ => Never<ShortPlan?>());
                break;
            case "display":
                ConnectScreens(0);
                _display.ConnectedDeviceId.Returns("Living Room TV");
                _display.LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>())
                    .Returns(_ => (Task)Never<bool>());
                break;
        }

        var load = _service.LoadAsync(performance, media);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(PlaybackService.PreLoadTimeout + TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<KHostException>(() => load.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("KH-LOAD-TIMEOUT", error.ReferenceCode);
        Assert.Equal($"Couldn't load “Total Eclipse”: {named} didn't answer within 30 seconds.", error.WhatHappened);
        Assert.Null(_service.CurrentPerformance);
        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.True(_logger.HasEntry(LogLevel.Warning, "Total Eclipse"));

        // Everything answers again, as it would for the next song.
        _mediaGate.EvaluateAsync(Arg.Any<MediaAction>(), Arg.Any<Media>(), Arg.Any<CancellationToken>()).Returns(PlaybackGateResult.Ok);
        _audioTracks.ReadTracksAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<AudioTrack>)[]);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        _shortPlans.ReadForAsync(Arg.Any<Media>(), Arg.Any<IReadOnlyList<StemSource>>(), Arg.Any<CancellationToken>()).Returns((ShortPlan?)null);
        _display.LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var (next, nextMedia) = CreateNextPerformance();
        await _service.LoadAsync(next, nextMedia).WaitAsync(TimeSpan.FromSeconds(5));
        await _service.PlayAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(next, _service.CurrentPerformance);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>The pre-load steps share one budget, not one each: two steps that each take most of
    /// it fail the load on the second, which the error names, as soon as the budget runs out.</summary>
    [Fact]
    public async Task LoadAsync_TwoSlowPreLoadSteps_ShareOneBudgetAndTheSecondIsNamed()
    {
        var (gateReached, answerGate, tracksReached, _) = SlowGateAndTracks();
        var (performance, media) = CreatePerformance();
        media.Title = "Total Eclipse";

        var load = _service.LoadAsync(performance, media);
        await gateReached.WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(PlaybackService.PreLoadTimeout * 0.6);
        answerGate();
        await tracksReached.WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(PlaybackService.PreLoadTimeout * 0.4 + TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<KHostException>(() => load.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("KH-LOAD-TIMEOUT", error.ReferenceCode);
        Assert.Equal("Couldn't load “Total Eclipse”: the audio tracks check didn't answer within 30 seconds.", error.WhatHappened);
        Assert.Null(_service.CurrentPerformance);
        Assert.Equal(PlaybackState.Stopped, _service.State);

        // Undone like any failed load, so the next song still loads and plays.
        _audioTracks.ReadTracksAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<AudioTrack>)[]);
        var (next, nextMedia) = CreateNextPerformance();
        await _service.LoadAsync(next, nextMedia).WaitAsync(TimeSpan.FromSeconds(5));
        await _service.PlayAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>Slow steps that together stay inside the budget still load, and every load starts
    /// with the whole budget again rather than what the last one left.</summary>
    [Fact]
    public async Task LoadAsync_SlowStepsInsideTheBudget_LoadAndTheNextLoadGetsAFreshBudget()
    {
        for (var turn = 0; turn < 2; turn++)
        {
            var (gateReached, answerGate, tracksReached, answerTracks) = SlowGateAndTracks();
            var (performance, media) = turn == 0 ? CreatePerformance() : CreateNextPerformance();

            var load = _service.LoadAsync(performance, media);
            await gateReached.WaitAsync(TimeSpan.FromSeconds(5));
            _clock.Advance(PlaybackService.PreLoadTimeout * 0.6);
            answerGate();
            await tracksReached.WaitAsync(TimeSpan.FromSeconds(5));
            _clock.Advance(PlaybackService.PreLoadTimeout * 0.3);
            answerTracks();

            await load.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(performance, _service.CurrentPerformance);
        }
    }

    /// <summary>The plugin's play check and the audio tracks check, each held until the test answers it.</summary>
    private (Task GateReached, Action AnswerGate, Task TracksReached, Action AnswerTracks) SlowGateAndTracks()
    {
        var gateReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<PlaybackGateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tracksReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tracks = new TaskCompletionSource<IReadOnlyList<AudioTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);

        _mediaGate.EvaluateAsync(Arg.Any<MediaAction>(), Arg.Any<Media>(), Arg.Any<CancellationToken>())
            .Returns(_ => { gateReached.TrySetResult(); return gate.Task; });
        _audioTracks.ReadTracksAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => { tracksReached.TrySetResult(); return tracks.Task; });

        return (gateReached.Task, () => gate.SetResult(PlaybackGateResult.Ok),
            tracksReached.Task, () => tracks.SetResult([]));
    }

    /// <summary>An ad's load onto the screen has a budget of its own, so a display that never answers
    /// fails the ad rather than holding the next song behind it.</summary>
    [Fact]
    public async Task PlayAdAsync_TheScreenNeverAnswersTheLoad_FailsTheAdWithinTheBudget()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>())
            .Returns(_ => { reached.TrySetResult(); return new TaskCompletionSource().Task; });

        var ad = _service.PlayAdAsync(new AdPlayback { Visual = CreateAd(), Duration = TimeSpan.FromSeconds(30) });
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(PlaybackService.PreLoadTimeout + TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<KHostException>(() => ad.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("Couldn't load “Happy Hour”: the screen didn't answer within 30 seconds.", error.WhatHappened);
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>Through the console's own start (Play Next, a singer's play button): the host sees
    /// the error, and the next press is not ignored as "still starting".</summary>
    [Fact]
    public async Task ConsoleStart_ThePreLoadTimesOut_ShowsTheErrorAndTheNextPressStillPlays()
    {
        var dialogs = Substitute.For<KHost.UserInterface.Services.IDialogService>();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _venue!.Settings.OutroStopSeconds = 3;
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => { reached.TrySetResult(); return new TaskCompletionSource<TimedLyrics?>().Task; });
        var (performance, media) = CreatePerformance();

        var start = KHost.UserInterface.Services.PlaybackStarts.LoadAndPlayAsync(
            _service, dialogs, performance, media, () => Task.CompletedTask, NullLogger.Instance);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(PlaybackService.PreLoadTimeout + TimeSpan.FromSeconds(1));
        await start.WaitAsync(TimeSpan.FromSeconds(5));

        await dialogs.Received(1).ShowErrorAsync(
            Arg.Is<KHostException>(e => e.ReferenceCode == "KH-LOAD-TIMEOUT"),
            Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>());

        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        var (next, nextMedia) = CreateNextPerformance();
        await KHost.UserInterface.Services.PlaybackStarts.LoadAndPlayAsync(
            _service, dialogs, next, nextMedia, () => Task.CompletedTask, NullLogger.Instance)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(next, _service.CurrentPerformance);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>A song that simply has no timed words (MP3+G, a video) is not a step that failed to
    /// answer: with the outro stop on it still loads and plays, and runs its outro out.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithNoTimedLyrics_StillPlaysWithTheOutroStopOn()
    {
        var service = MakeService(TimeSpan.Zero, outroStopSeconds: 3);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromSeconds(60);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);

        await service.LoadAsync(performance, media).WaitAsync(TimeSpan.FromSeconds(5));
        await service.PlayAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await PlayToAsync(service, TimeSpan.FromSeconds(30)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(performance, service.CurrentPerformance);
        Assert.Equal(PlaybackState.Playing, service.State);
    }

    [Fact]
    public async Task LoadAsync_AfterAFailedLoad_TheNextLoadStillWorks()
    {
        var (failed, failedMedia) = CreatePerformance();

        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(failed, failedMedia));

        // The stream opens again, as it would for a different song.
        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(call => new MediaStreamSession
            {
                Id = "stream-recovered",
                SourcePath = call.ArgAt<string>(0),
                PlaylistUrl = "http://host/media/stream-recovered/stream.m3u8",
                StartOffset = call.ArgAt<TimeSpan>(1),
                Pitch = call.ArgAt<int>(2),
                Tempo = call.ArgAt<int>(3),
            });

        var (next, nextMedia) = CreatePerformance();

        await _service.LoadAsync(next, nextMedia);

        Assert.Equal(next.Id, _service.CurrentPerformance?.Id);
    }

    [Fact]
    public async Task Load_SetsCurrentPerformanceAndMedia_AndResetsPosition()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        Assert.Same(performance, _service.CurrentPerformance);
        Assert.Same(media, _service.CurrentMedia);
        Assert.Equal(TimeSpan.Zero, _service.Position);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    [Fact]
    public async Task Load_AnnouncesPlaybackChanged()
    {
        var raised = false;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => raised = true);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        Assert.True(raised);
    }

    [Theory]
    [InlineData(MediaStatus.Downloading)]
    [InlineData(MediaStatus.Broken)]
    [InlineData(MediaStatus.Processing)]
    [InlineData(MediaStatus.Unknown)]
    public async Task LoadAsync_RefusesMediaThatIsNotReady(MediaStatus status)
    {
        var (performance, media) = CreatePerformance();
        media.Status = status;

        await _service.LoadAsync(performance, media);

        Assert.Null(_service.CurrentPerformance);
        Assert.Null(_service.CurrentMedia);
        await _queueService.DidNotReceive().MoveUserToStartAsync(Arg.Any<Guid>());
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
    }

    [Fact]
    public async Task LoadAsync_ReadyMedia_Loads()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        Assert.Same(performance, _service.CurrentPerformance);
    }

    [Fact]
    public async Task LoadAsync_GateBlocksTheMedia_RefusesAndFlashesTheReason()
    {
        var (performance, media) = CreatePerformance();
        _mediaGate.EvaluateAsync(Arg.Any<MediaAction>(), media, Arg.Any<CancellationToken>())
            .Returns(new PlaybackGateResult(false, "Sign in to the provider to play this track."));

        await _service.LoadAsync(performance, media);

        Assert.Null(_service.CurrentPerformance);
        Assert.Null(_service.CurrentMedia);
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
        _flash.Received(1).Show("Sign in to the provider to play this track.", FlashType.Warning);
    }

    /// <summary>The moment decides the answer, so a load must ask about the play. Asked as a queue
    /// instead, a gate that prompts on enqueue would open a sign-in dialog over a room mid-show.
    /// </summary>
    [Fact]
    public async Task LoadAsync_AsksTheGateAboutPlaying()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        await _mediaGate.Received().EvaluateAsync(MediaAction.Play, media, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAsync_GateAllowsTheMedia_Loads()
    {
        var (performance, media) = CreatePerformance();
        _mediaGate.EvaluateAsync(Arg.Any<MediaAction>(), media, Arg.Any<CancellationToken>()).Returns(PlaybackGateResult.Ok);

        await _service.LoadAsync(performance, media);

        Assert.Same(performance, _service.CurrentPerformance);
        _flash.DidNotReceive().Show(Arg.Any<string>(), Arg.Any<FlashType>());
    }

    [Fact]
    public async Task PlayAsync_DoesNothing_WhenNoMediaLoaded()
    {
        var announced = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref announced));

        await _service.PlayAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentlyPerformingUserId);

        // The broker hands it on after the screens' own handler, so give a stray one time to land.
        await WaitForAsync(() => Volatile.Read(ref announced) > 0);
        Assert.Equal(0, Volatile.Read(ref announced));
    }

    [Fact]
    public async Task PlayAsync_TransitionsToPlaying_AndMarksUserPerforming()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Equal(performance.SingerId, _service.CurrentlyPerformingUserId);
    }

    [Fact]
    public async Task PlayAsync_MovesUserToStart()
    {
        var (performance, media) = CreatePerformance();
        var user = new KHostUser { Id = performance.SingerId, Name = "Alice" };
        _queueService.Users.Returns(new[] { user }.AsReadOnly());

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _queueService.Received(1).MoveUserToStartAsync(performance.SingerId);
    }

    [Fact]
    public async Task PlayAsync_IsNoOp_WhenAlreadyPlaying()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PlayCommand>());

        var announced = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref announced));

        await _service.PlayAsync();

        // A second Play would tell the screens to play again and the console the song started again.
        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PlayCommand>());
        Assert.Equal(PlaybackState.Playing, _service.State);

        // The broker hands it on after the screens' own handler, so give a stray one time to land.
        await WaitForAsync(() => Volatile.Read(ref announced) > 0);
        Assert.Equal(0, Volatile.Read(ref announced));
    }

    [Fact]
    public async Task Pause_TransitionsToPaused_AndRetainsPerformingId()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.PauseAsync();

        Assert.Equal(PlaybackState.Paused, _service.State);
        Assert.Equal(performance.SingerId, _service.CurrentlyPerformingUserId);
    }

    [Fact]
    public async Task Pause_IsNoOp_WhenNotPlaying()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        await _service.PauseAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    [Fact]
    public async Task StopAsync_ResetsStateAndClearsCurrentMedia()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
        Assert.Null(_service.CurrentlyPerformingUserId);
        Assert.Equal(TimeSpan.Zero, _service.Position);
    }

    [Fact]
    public async Task Load_ResetsPerforming_OfPreviousUser()
    {
        var (perf1, media1) = CreatePerformance();
        var (perf2, media2) = CreatePerformance();

        await _service.LoadAsync(perf1, media1);
        await _service.PlayAsync();

        await _service.LoadAsync(perf2, media2);

        Assert.Null(_service.CurrentlyPerformingUserId);
        Assert.Same(perf2, _service.CurrentPerformance);
    }

    [Fact]
    public async Task StopAsync_RotatesQueueForFinishedSinger()
    {
        var (performance, media) = CreatePerformance();
        var user = new KHostUser { Id = performance.SingerId, Name = "Alice" };
        _queueService.Users.Returns(new[] { user }.AsReadOnly());

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        // Which rotation applies is the queue service's call; playback only reports who finished.
        await _queueService.Received().RotateQueueAsync(performance.SingerId);
        await _performanceService.Received().DequeueAsync(performance.SingerId, performance.Id);
    }

    [Fact]
    public async Task StopAsync_DequeuesPerformance()
    {
        var (performance, media) = CreatePerformance();
        var user = new KHostUser { Id = performance.SingerId, Name = "Alice" };
        _queueService.Users.Returns(new[] { user }.AsReadOnly());

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.StopAsync();

        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
    }

    [Fact]
    public async Task StopAsync_WhenNothingLoaded_DoesNotCallDequeue()
    {
        await _service.StopAsync();

        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }


    [Fact]
    public async Task PlayAsync_BroadcastsPlayCommand()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PlayCommand>());
    }

    /// <summary>A display's DisplaysChanged is announced off the hub thread and can land after the
    /// song reached that same session; it must not replay the song on top of itself.</summary>
    /// <remarks>The race behind a PlayCommand counted twice under load, made deterministic: the
    /// announcement for the receiver's session is held back until after the load and play.</remarks>
    [Fact]
    public async Task DisplaysChanged_ForTheSessionTheSongWasLoadedOnto_ReplaysNothing()
    {
        ConnectScreens(0);
        await Task.Delay(100);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.SessionId.Returns(Guid.NewGuid());

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _broker.PublishAsync(new DisplaysChanged());
        await Task.Delay(200);

        Assert.Equal(1, DisplayLoads());
        await _display.Received(1).PlayAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAsync_ASongWithWords_SendsThemToTheScreens()
    {
        var (performance, media) = CreatePerformance();
        var lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) };
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(lyrics);

        await _service.LoadAsync(performance, media);

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<SetTimedLyricsCommand>(command => ReferenceEquals(command.Lyrics, lyrics)));
    }

    [Fact]
    public async Task LoadAsync_ASongWithNoWords_StillSendsSoTheLastSongsAreCleared()
    {
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);

        await _service.LoadAsync(performance, media);

        // Skipping the send leaves the previous song's words lit over this one.
        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<SetTimedLyricsCommand>(command => command.Lyrics == null));
    }

    [Fact]
    public async Task LoadAsync_TheLyricsCannotBeRead_LoadsTheSongAnyway()
    {
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<TimedLyrics?>>(_ => throw new InvalidDataException("bad timing"));

        await _service.LoadAsync(performance, media);

        // A plugin that cannot read its own file costs the words, never the song.
        Assert.Equal(media.Id, _service.CurrentMedia?.Id);
        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
    }

    [Fact]
    public async Task StopAsync_BroadcastsStopCommand()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<StopCommand>());
    }

    [Fact]
    public async Task HasConnectedScreenAsync_IsTrue_WhenAScreenIsAttached()
    {
        Assert.True(await _service.HasConnectedScreenAsync());
    }

    [Fact]
    public async Task HasConnectedScreenAsync_IsFalse_WhenNoScreensAreAttached()
    {
        ConnectScreens(0);

        Assert.False(await _service.HasConnectedScreenAsync());
    }

    [Fact]
    public async Task PlayAsync_DoesNotStart_WhenNoScreensAreConnected()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        ConnectScreens(0);

        await _service.PlayAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentlyPerformingUserId);
    }

    [Fact]
    public async Task PlayAsync_DoesNotBroadcast_WhenNoScreensAreConnected()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        ConnectScreens(0);

        var announced = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref announced));

        await _service.PlayAsync();

        // With nothing connected no play can reach a screen anyway; what the refusal keeps back
        // is the console being told the song started. The broker hands it on after the screens'
        // own handler, so give a stray one time to land.
        await WaitForAsync(() => Volatile.Read(ref announced) > 0);
        Assert.Equal(0, Volatile.Read(ref announced));
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<PlayCommand>());

        // The control: the same Play with a screen connected does both.
        ConnectScreens(1);
        await _service.PlayAsync();

        Assert.True(await WaitForBroadcastAsync<PlayCommand>());
        await WaitForAsync(() => Volatile.Read(ref announced) > 0);
        Assert.True(Volatile.Read(ref announced) > 0, "the console was never told the song started");
    }

    [Fact]
    public async Task PlayAsync_WithNoScreens_LeavesThePerformanceQueued()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromSeconds(30);
        await _service.LoadAsync(performance, media);

        ConnectScreens(0);

        await _service.PlayAsync();

        // Well past the song's end: a clock started without a screen would run the turn out here
        // and dequeue the singer, who never sang a note.
        await PlayToAsync(_service, TimeSpan.FromMinutes(2));

        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        Assert.Same(performance, _service.CurrentPerformance);
        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Equal(TimeSpan.Zero, _service.Position);

        // The control: with a screen connected, the same Play and the same run of time end the turn.
        ConnectScreens(1);
        await _service.SyncDisplaySessionAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await _service.PlayAsync();

        await PlayToAsync(_service, TimeSpan.FromMinutes(2));

        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        Assert.Null(_service.CurrentPerformance);
    }

    [Fact]
    public async Task PlayAsync_Starts_OnceAScreenConnects()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        ConnectScreens(0);
        await _service.PlayAsync();
        Assert.Equal(PlaybackState.Stopped, _service.State);

        ConnectScreens(1);
        await _service.PlayAsync();

        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>Nothing enumerates the hub to answer this any more — the screens report their own
    /// connection from a field, precisely so a Blazor render cannot block on the hub's lock. What
    /// is left to survive is a provider that throws when asked.</summary>
    [Fact]
    public async Task HasConnectedScreenAsync_IsFalse_WhenAProviderThrows()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns(_ => throw new InvalidOperationException("transport down"));

        Assert.False(await _service.HasConnectedScreenAsync());
    }

    [Fact]
    public async Task ScreenDisconnect_PausesPlayback_WhenNoScreensRemain()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        ConnectScreens(0);
        RaiseScreenDisconnected();

        Assert.True(await WaitForStateAsync(PlaybackState.Paused));
        Assert.Same(performance, _service.CurrentPerformance);
    }

    /// <summary>The ordinary case: nothing told the provider this was coming, so it reads as what
    /// it is — a crash, not a choice — and the operator sees a warning, not an information line.</summary>
    [Fact]
    public async Task ScreenDisconnect_WithNoRequestBehindIt_LogsAWarning()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        ConnectScreens(0);
        RaiseScreenDisconnected();

        Assert.True(await WaitForParkedAtStartAsync());
        Assert.True(_logger.HasEntry(LogLevel.Warning, "went away mid-performance"));
        Assert.False(_logger.HasEntry(LogLevel.Information, "disconnected"));
    }

    /// <summary>A provider that reports the loss as one it asked for — a deliberate Turn Off, a
    /// switch, or a host shutdown — must not read as the display having crashed.</summary>
    [Fact]
    public async Task ScreenDisconnect_ThatTheProviderMarkedAsRequested_LogsInformationInstead()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // The screen is the one PlaybackService reads this from, and the one Turn Off/switch/
        // shutdown call it on: marking it before it drops is what makes the loss expected.
        _screensProvider!.NotifyDisconnectRequested();

        ConnectScreens(0);
        RaiseScreenDisconnected();

        Assert.True(await WaitForParkedAtStartAsync());
        Assert.True(_logger.HasEntry(LogLevel.Information, "disconnected"));
        Assert.False(_logger.HasEntry(LogLevel.Warning, "went away mid-performance"));
    }

    [Fact]
    // Two screens can no longer both register, so the question this used to ask is now asked
    // across providers: the room still has the song if a television is carrying it.
    public async Task ScreenDisconnect_KeepsPlaying_WhenADisplayStillCarriesTheSong()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        _display.ConnectedDeviceId.Returns("Living Room TV");
        ConnectScreens(0);
        RaiseScreenDisconnected();

        Assert.False(await WaitForStateAsync(PlaybackState.Paused));
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task ScreenDisconnect_IsIgnored_WhenNotPlaying()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(3);
        await _service.LoadAsync(performance, media);

        // Cued past the intro before Play, so the loss handler's rewind to the start would show.
        await _service.SeekAsync(TimeSpan.FromSeconds(45));
        Assert.Equal(TimeSpan.FromSeconds(45), _service.Position);

        var announced = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref announced));

        ConnectScreens(0);
        RaiseScreenDisconnected();

        // The loss handler runs detached; running the same sync here waits its turn behind it.
        await _service.SyncDisplaySessionAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Equal(TimeSpan.FromSeconds(45), _service.Position);

        // The broker hands it on after the screens' own handler, so give a stray one time to land.
        await WaitForAsync(() => Volatile.Read(ref announced) > 0);
        Assert.Equal(0, Volatile.Read(ref announced));
    }

    [Fact]
    public async Task ScreenDisconnect_AfterDispose_DoesNotPause()
    {
        var service = MakeService(TimeSpan.Zero);
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        service.Dispose();

        ConnectScreens(0);
        RaiseScreenDisconnected();

        // Same again: a disposed service must not react at all, so there is nothing to poll for.
        await Task.Delay(150);
        Assert.Equal(PlaybackState.Playing, service.State);
    }

    [Fact]
    public async Task ScreenReconnect_ReloadsCurrentMediaOntoTheNewScreen()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        // A screen that joins mid-session has nothing loaded; a bare PlayCommand would be rejected.
        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>());
    }

    [Fact]
    public async Task ScreenReconnect_ASongWithWords_SendsThemToTheJoiningScreen()
    {
        var (performance, media) = CreatePerformance();
        var lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) };
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(lyrics);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        // The words are sent once, when the song starts, to whoever is connected then. Without
        // this a screen that joins mid-song plays the audio and draws nothing.
        Assert.True(await WaitForBroadcastAsync<SetTimedLyricsCommand>());
    }

    [Fact]
    public async Task ScreenReconnect_AfterTheSongEnded_SendsNoStaleWords()
    {
        var (performance, media) = CreatePerformance();
        var lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) };
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(lyrics);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.StopAsync();
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        // Nothing is loaded, so the joiner gets the venue's card. Holding the last song's words
        // would light them over it.
        Assert.False(await WaitForBroadcastAsync<SetTimedLyricsCommand>());
    }

    [Fact]
    public async Task ScreenReconnect_SeeksToTheCurrentPosition()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await _service.TickAsync();
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<SeekCommand>());
    }

    /// <summary>A host pause landing between the sync's awaited display calls must win: replaying
    /// PlayCommand afterwards would restart the song over the host's own pause.</summary>
    [Fact]
    public async Task ScreenRejoining_HostPausesWhileTheSyncIsInFlight_DoesNotReplay()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await _service.TickAsync();
        _screenServer.ClearReceivedCalls();

        // Blocks the sync mid-flight, after the reload and before the trailing play/pause decision,
        // without blocking PauseAsync's own PauseCommand, which is not gated on this.
        var gate = new TaskCompletionSource();
        _screenServer.BroadcastCommandAsync(Arg.Any<IScreenCommand>()).Returns(async call =>
        {
            if (call.Arg<IScreenCommand>() is SetTimedLyricsCommand)
                await gate.Task;
        });

        RaiseScreenConnected();

        // The sync must actually be parked on the gate before the host acts, or the pause below
        // would race a sync that had not started yet.
        Assert.True(await WaitForBroadcastAsync<SetTimedLyricsCommand>());

        await _service.PauseAsync();
        Assert.Equal(PlaybackState.Paused, _service.State);

        gate.SetResult();

        // Give the freed sync a chance to finish running past the point it would have replayed.
        await WaitForAsync(() => _screenServer.ReceivedCalls().Any(c =>
            c.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync) &&
            c.GetArguments().FirstOrDefault() is SeekCommand));

        Assert.Equal(PlaybackState.Paused, _service.State);
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<PlayCommand>());
    }

    /// <summary>A screen joining while the song's first encode is still starting must not start
    /// another: the load in flight reaches it anyway, and a second one is never closed.</summary>
    [Fact]
    public async Task ScreenConnect_WhileTheSongIsStillRendering_OpensNoSecondStreamAndSendsNoEmptyLoad()
    {
        var (performance, media) = CreatePerformance();
        var opens = 0;
        var rendering = new TaskCompletionSource();
        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var n = Interlocked.Increment(ref opens);
                await rendering.Task;
                return new MediaStreamSession
                {
                    Id = $"stream-{n}",
                    SourcePath = call.ArgAt<string>(0),
                    PlaylistUrl = $"http://host/media/stream-{n}/stream.m3u8",
                    StartOffset = call.ArgAt<TimeSpan>(1),
                    Pitch = call.ArgAt<int>(2),
                    Tempo = call.ArgAt<int>(3),
                };
            });

        var loading = _service.LoadAsync(performance, media);
        await WaitForAsync(() => Volatile.Read(ref opens) == 1);
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        // Waited out: the assertion is that the sync does nothing, which has no state to wait for.
        await WaitForAsync(() => Volatile.Read(ref opens) > 1 || _screenServer.ReceivedCalls().Any(c =>
            c.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync) &&
            c.GetArguments().FirstOrDefault() is LoadMediaCommand));

        Assert.Equal(1, Volatile.Read(ref opens));
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());

        rendering.SetResult();
        await loading;
    }

    [Fact]
    public async Task ScreenStateReports_MoveTheHostsPosition()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        RaiseScreenState(TimeSpan.FromSeconds(40));
        RaiseScreenState(TimeSpan.FromSeconds(41));

        Assert.Equal(TimeSpan.FromSeconds(41), _service.Position);
    }

    [Fact]
    public async Task Play_DuringAStopFade_ReloadsTheScreens()
    {
        var service = MakeService(TimeSpan.FromSeconds(5));

        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.TickAsync();

        var stopping = service.StopAsync();
        await WaitForAsync(() => service.State == PlaybackState.Stopping);
        _screenServer.ClearReceivedCalls();

        await service.PlayAsync();

        // The screens were told to fade out and drop the media; flipping our own state back to
        // Playing does not undo that for them, so the media has to be handed back.
        Assert.Contains(_screenServer.ReceivedCalls(),
            c => c.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync)
                 && c.GetArguments().FirstOrDefault() is LoadMediaCommand);

        Assert.Equal(PlaybackState.Playing, service.State);

        // The stop's own deadline passing must not take the resumed song down after all.
        _clock.Advance(TimeSpan.FromSeconds(5));
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackState.Playing, service.State);
        Assert.Same(media, service.CurrentMedia);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        service.Dispose();
    }

    [Fact]
    public async Task Play_IsAllowed_WithOnlyACastReceiverConnected()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // A television and nothing else attached is the setup a display provider is for.
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task Play_IsStillRefused_WithNoScreenAndNoDevice()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns((string?)null);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // Nothing is playing the song, so the clock must not run the singer's turn away.
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    [Fact]
    public async Task Position_FollowsTheReceiver_WhenNoScreenIsUp()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // The receiver is seconds behind the host's own clock; the host has to take its word.
        _display.PlaybackStatusChanged += Raise.Event<EventHandler<DisplayPlaybackStatus>>(_display,
            new DisplayPlaybackStatus
            {
                Position = TimeSpan.FromSeconds(12),
                IsPlaying = true,
                SampledAtUtc = Now,
            });

        Assert.Equal(TimeSpan.FromSeconds(12), _service.Position);
    }

    [Fact]
    public async Task Position_IgnoresADisplayThatIsNotCarryingTheSong()
    {
        ConnectScreens(1);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        _display.PlaybackStatusChanged += Raise.Event<EventHandler<DisplayPlaybackStatus>>(_display,
            new DisplayPlaybackStatus
            {
                Position = TimeSpan.FromMinutes(3),
                IsPlaying = true,
                SampledAtUtc = Now,
            });

        // One display carries the song, and it alone defines the clock: a receiver reporting after
        // the host switched to the screen is describing a song it no longer plays.
        Assert.Equal(TimeSpan.Zero, _service.Position);
    }

    [Fact]
    public async Task Playback_DrivesAConnectedCastReceiver()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // A receiver is not a screen, so nothing broadcasts to it; playback has to drive it.
        await _display.Received(1).LoadAsync(
            Arg.Is<DisplayLoad>(c =>
                c.StreamUrl == "http://host/media/stream-1/stream.m3u8"
                && c.StartOffset == TimeSpan.Zero
                && c.Tempo == 0),
            Arg.Any<CancellationToken>());
        await _display.Received(1).PlayAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Playback_TouchesNothing_WhenNoCastReceiverIsConnected()
    {
        _display.ConnectedDeviceId.Returns((string?)null);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.PauseAsync();

        await _display.DidNotReceive().LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>());
        await _display.DidNotReceive().PlayAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Playback_SurvivesAReceiverThatRefuses()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.PlayAsync(Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("receiver went away"));

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // A television switched off mid-song must not take the performance down with it.
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task ACastSessionAppearingMidSong_IsCaughtUpToWhereTheRoomIs()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _display.ClearReceivedCalls();

        // Selected after the song started: a receiver holds no timeline and hears nothing about
        // a load it was not connected for.
        ConnectCast();

        Assert.True(await WaitForCastLoadAsync());
        await _display.Received(1).PlayAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ACastSessionAppearingMidSong_IsNotStarted_WhenTheSongIsPaused()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.PauseAsync();
        _display.ClearReceivedCalls();

        ConnectCast();

        // Loaded so the picture is there, but starting it would have the television playing on
        // its own while the room is parked.
        Assert.True(await WaitForCastLoadAsync());
        await _display.DidNotReceive().PlayAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ACastSessionAppearingMidSong_IsMovedToTheCurrentPosition()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(45));
        _display.ClearReceivedCalls();

        ConnectCast();

        // Loading alone starts the stream from its own zero, which is a receiver forty-five
        // seconds behind the room.
        Assert.True(await WaitForCastLoadAsync());
        await _display.Received().SeekAsync(TimeSpan.FromSeconds(45), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARestartedCastReceiver_IsPutBackOnTheSong()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        ConnectCast();
        Assert.True(await WaitForCastLoadAsync());
        _display.ClearReceivedCalls();

        // Same device, new session: what a receiver that restarted looks like. It has forgotten
        // the song, so being told nothing would leave a black television and a playing room.
        _display.SessionId.Returns(Guid.NewGuid());
        await _broker.PublishAsync(new DisplaysChanged());

        Assert.True(await WaitForCastLoadAsync());
    }

    [Fact]
    public async Task ACastSessionThatHasNotChanged_IsLeftAlone()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        ConnectCast();
        Assert.True(await WaitForCastLoadAsync());
        _display.ClearReceivedCalls();

        // DisplaysChanged is announced for discovery too; reloading on every one of them would
        // restart the song on the television whenever a device appeared on the network.
        await _broker.PublishAsync(new DisplaysChanged());
        await Task.Delay(100);

        await _display.DidNotReceive().LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ACastSessionAppearingWithNothingPlaying_LoadsNothing()
    {
        ConnectCast();
        await Task.Delay(100);

        // Nothing is open to hand over, and opening one to fill the silence would start an
        // ffmpeg for a song no one asked for.
        await _display.DidNotReceive().LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Selecting a device, as the Screens dialog does: a connection and an announcement.</summary>
    /// <summary>A switch, not an addition: one display at a time, so the screen goes as the
    /// receiver arrives. The receiver first, or the screen's loss would park the song.</summary>
    private void ConnectCast()
    {
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.SessionId.Returns(Guid.NewGuid());
        ConnectScreens(0);

        _broker.Announce(new DisplaysChanged());
    }

    private async Task<bool> WaitForCastLoadAsync()
    {
        for (var i = 0; i < 100; i++)
        {
            if (_display.ReceivedCalls().Any(c =>
                    c.GetMethodInfo().Name == nameof(IDisplayProvider.LoadAsync)))
                return true;

            await Task.Delay(10);
        }

        return false;
    }

    [Fact]
    public async Task Load_OpensAHostStream_AndSendsItsUrlToTheScreens()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        await _mediaStreams.Received(1).OpenAsync(media.FilePath, TimeSpan.Zero, 0, 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());

        var command = LastBroadcast<LoadMediaCommand>();
        Assert.NotNull(command);
        Assert.Equal("http://host/media/stream-1/stream.m3u8", command.StreamUrl);
    }

    [Fact]
    public async Task ScreenReconnect_ReusesTheRunningEncode_RatherThanStartingASecond()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        RaiseScreenConnected();
        Assert.True(await WaitForBroadcastAsync<PlayCommand>());

        // One host encode per song is the whole reason ffmpeg moved off the screens.
        await _mediaStreams.Received(1).OpenAsync(
            Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Stop_ClosesTheHostStream()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        // An orphaned ffmpeg would keep encoding a song nobody is playing.
        await _mediaStreams.Received().CloseAsync("stream-1");
    }

    [Fact]
    public async Task Load_ClosesThePreviousStream_BeforeOpeningTheNext()
    {
        var (firstPerformance, firstMedia) = CreatePerformance();
        await _service.LoadAsync(firstPerformance, firstMedia);

        var (secondPerformance, secondMedia) = CreatePerformance();
        await _service.LoadAsync(secondPerformance, secondMedia);

        await _mediaStreams.Received().CloseAsync("stream-1");
        Assert.Equal(2, _streamsOpened);
    }

    [Fact]
    public async Task Load_FailsPresentably_WhenTheEncodeCannotStart()
    {
        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns<MediaStreamSession>(_ => throw new FileNotFoundException("gone"));

        var (performance, media) = CreatePerformance();

        // No stream means no playback: the screen plays the host's encode, so a load that
        // could not start one has nothing to send and must not be passed off as success.
        var error = await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        Assert.Null(LastBroadcast<LoadMediaCommand>());

        // Presentable, because this one reaches the host rather than only the log.
        Assert.Contains(media.Title, error.WhatHappened);
        Assert.NotEmpty(error.Suggestion);
        Assert.Equal("KH-STREAM-OPEN", error.ReferenceCode);
        Assert.IsType<FileNotFoundException>(error.InnerException);
    }

    [Fact]
    public async Task ScreenReconnect_WhileStillPlaying_ResumesTheScreen()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        // A screen returning under the same id supersedes its own tracked connection, so the
        // stale socket's disconnect is discarded and no resume is ever pending.
        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<PlayCommand>());
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task ScreenReconnect_WhileStillPlaying_HoldsThePositionUntilTheScreenHasLoaded()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await _service.TickAsync();

        var loading = new TaskCompletionSource();
        _screenServer.BroadcastCommandAsync(Arg.Any<LoadMediaCommand>()).Returns(_ => loading.Task);
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();
        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>());

        // The load is still in flight. A clock left running here is what makes the screen resume
        // behind the UI, because the seek was aimed at where the song was when it started loading.
        var held = _service.Position;
        Assert.Equal(TimeSpan.FromMilliseconds(10), held);

        // Past a clock interval, so a clock left running would have ticked.
        _clock.Advance(TimeSpan.FromMilliseconds(700));
        Assert.Equal(held, _service.Position);

        loading.SetResult();
    }

    [Fact]
    public async Task ScreenReconnect_DoesNothing_WhenNoMediaIsLoaded()
    {
        RaiseScreenConnected();

        Assert.False(await WaitForBroadcastAsync<LoadMediaCommand>());
    }

    // One outcome, whatever the venue says, because a receiver's idea of where it was is its own:
    // it buffers seconds ahead, reports a position it has not reached, and comes back having
    // forgotten the session. Starting the turn again is the one thing a host can predict.
    [Fact]
    public async Task ScreenDisconnect_PausesAndRewindsToTheStart()
    {
        var performance = await PlayThenLoseAllScreensAsync(tick: true);

        Assert.True(await WaitForParkedAtStartAsync());
        Assert.Same(performance, _service.CurrentPerformance);
    }

    /// <summary>The song waits on the play button rather than lurching back to life under a singer
    /// who has stopped expecting it.</summary>
    [Fact]
    public async Task ScreenDisconnect_DoesNotAutoResume_WhenAScreenReturns()
    {
        await PlayThenLoseAllScreensAsync();
        Assert.True(await WaitForStateAsync(PlaybackState.Paused));

        ConnectScreens(1);
        RaiseScreenConnected();

        Assert.False(await WaitForStateAsync(PlaybackState.Playing));
        Assert.Equal(PlaybackState.Paused, _service.State);
    }

    /// <summary>Losing the picture is not losing the turn: the singer keeps their place.</summary>
    [Fact]
    public async Task ScreenDisconnect_KeepsTheSongLoaded()
    {
        await PlayThenLoseAllScreensAsync();

        Assert.True(await WaitForStateAsync(PlaybackState.Paused));
        Assert.NotNull(_service.CurrentPerformance);
        Assert.NotNull(_service.CurrentMedia);
    }

    /// <summary>Nothing is read from the venue any more, so a console with none behaves the same.</summary>
    [Fact]
    public async Task ScreenDisconnect_BehavesTheSame_WithNoVenueSelected()
    {
        _venue = null;
        await PlayThenLoseAllScreensAsync(tick: true);

        Assert.True(await WaitForParkedAtStartAsync());
    }

    /// <summary>A key change opens its stream at the playhead, so parked at the start the song sits
    /// behind it: handed that stream, the returning screen resumed where the key changed.</summary>
    [Fact]
    public async Task ScreenReconnect_ParkedBehindARebuiltStream_ReopensItAtTheStart()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(45));
        await _service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));

        ConnectScreens(0);
        Assert.True(await WaitForParkedAtStartAsync());
        _screenServer.ClearReceivedCalls();

        ConnectScreens(1);

        Assert.True(await WaitForStreamsOpenedAsync(3));
        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>());
        var load = LastBroadcast<LoadMediaCommand>();
        Assert.NotNull(load);
        Assert.Equal("http://host/media/stream-3/stream.m3u8", load.StreamUrl);
        Assert.Equal(TimeSpan.Zero, load.StreamStartOffset);
        Assert.Equal(2, _service.Pitch);
    }

    /// <summary>A stream that already opens at the start holds the parked playhead, so a returning
    /// screen takes it rather than paying for a second encode.</summary>
    [Fact]
    public async Task ScreenReconnect_ParkedOnAStreamFromTheStart_ReusesIt()
    {
        await PlayThenLoseAllScreensAsync(tick: true);
        Assert.True(await WaitForParkedAtStartAsync());
        _screenServer.ClearReceivedCalls();

        ConnectScreens(1);

        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>());
        Assert.Equal("http://host/media/stream-1/stream.m3u8", LastBroadcast<LoadMediaCommand>()?.StreamUrl);
        Assert.Equal(1, _streamsOpened);
    }

    private async Task<Performance> PlayThenLoseAllScreensAsync(bool tick = false)
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        if (tick)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(10));
            await _service.TickAsync();
        }

        ConnectScreens(0);
        RaiseScreenDisconnected();

        return performance;
    }

    // --- stems a display mixes for itself ---

    /// <summary>Arms the stand-in renderer to answer with stems, as a stems-only format's own would.</summary>
    /// <remarks>What a renderer decides is its own business and is tested where it lives; these
    /// only care that the host asks it, passes on what it says, and drives it afterwards.</remarks>
    private void RendererOffersStems(params AudioTrackRole[] roles)
        => _renderer.Rendition = new MediaRendition
        {
            Stems = [.. roles.Select((role, i) => new StemSource(
                i,
                role,
                $"http://host/media/stems/stem{i}.ogg",
                role == AudioTrackRole.Music ? AudioMix.MaxVolume : 50))],
            SeekableInPlace = true,
        };

    /// <summary>Captures level and formatted message rather than asserting on NSubstitute's
    /// generic <c>Log&lt;TState&gt;</c>, which cannot be matched by type from outside the framework.</summary>
    private sealed class RecordingLogger : ILogger<PlaybackService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        public bool HasEntry(LogLevel level, string containing)
            => Entries.Any(e => e.Level == level && e.Message.Contains(containing));
    }

    /// <summary>A renderer that answers only when a test has armed it, and claims everything.</summary>
    private sealed class StubRenderer : IMediaRenderer
    {
        public MediaRendition? Rendition { get; set; }

        /// <summary>Answers per request when set, ahead of <see cref="Rendition"/>.</summary>
        public Func<MediaRenderRequest, MediaRendition?>? Answer { get; set; }

        public MediaRenderRequest? LastRequest { get; private set; }

        /// <summary>Answered instead of anything else when set: a renderer still working, or one
        /// that never answers.</summary>
        public Task<MediaRendition?>? Pending { get; set; }

        public bool CanRender(string filePath) => true;

        public Task<MediaRendition?> RenderAsync(MediaRenderRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;

            if (Pending is { } pending)
                return pending;

            // Null falls through to the fallback, which is every test that never armed this.
            return Task.FromResult(Answer is { } answer ? answer(request) : Rendition);
        }
    }

    private void TracksAre(params AudioTrackRole[] roles)
        => _audioTracks
            .ReadTracksAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<AudioTrack>>(
                [.. roles.Select((role, i) => new AudioTrack(i, role, role.ToString()))]);

    /// <summary>A stems-only format on a mixing screen has no encoded stream at all; a screen that
    /// rejoins still gets the stems, or it sits silent through the rest of the song.</summary>
    [Fact]
    public async Task ScreenReconnect_AStemsOnlySong_ReplaysTheStems()
    {
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>(load => load.StreamUrl is null && load.Stems.Count == 2));
    }

    /// <summary>A receiver cannot mix what it was never encoded, so it is not handed bare stems.</summary>
    [Fact]
    public async Task DisplayJoining_AStemsOnlySongOnADeviceThatCannotMix_IsNotReplayedOntoIt()
    {
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.Devices.Returns([new DisplayDevice { Id = "Living Room TV", Name = "TV", IsConnected = true }]);
        _display.SessionId.Returns(Guid.NewGuid());
        _display.ClearReceivedCalls();

        await _broker.PublishAsync(new DisplaysChanged());
        await Task.Delay(100);

        await _display.DidNotReceive().LoadAsync(Arg.Any<DisplayLoad>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Load_HandsOverWhateverTheRendererAnswered()
    {
        // What to offer is the renderer's decision and is tested where that decision lives. The
        // host's job is to ask, and to send on what it was given rather than rebuilding it.
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        var load = LastBroadcast<LoadMediaCommand>();
        Assert.NotNull(load);
        Assert.Equal(
            [AudioTrackRole.Music, AudioTrackRole.Lead],
            load.Stems.Select(stem => stem.Role));

        // Nothing was encoded for it, so there is no stream to name.
        Assert.Null(load.StreamUrl);
        Assert.False(await WaitForStreamsOpenedAsync(1));
    }

    [Fact]
    public async Task Load_TellsTheRendererTheKeyTheSpeedAndWhatTheDisplayCanTake()
    {
        // Everything the renderer needs to decide with. Sent wrong, a stems-only format would be
        // handed to a screen as raw stems at the written key while the song's clock ran at the
        // asked-for rate.
        var (performance, media) = CreatePerformance();
        performance.Pitch = 2;
        performance.Tempo = -30;

        await _service.LoadAsync(performance, media);

        var request = _renderer.LastRequest;
        Assert.NotNull(request);
        Assert.Equal(media.FilePath, request.FilePath);
        Assert.Equal(2, request.Pitch);
        Assert.Equal(-30, request.Tempo);
        Assert.True(request.Target.MixesStems);
    }

    [Fact]
    public async Task Load_TellsTheRendererNothingMixes_WhenTheDisplayCannot()
    {
        // A device hearing the host's own mix needs the encode, so offering stems is waste.
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.Devices.Returns([new DisplayDevice { Id = "Living Room TV", Name = "Living Room TV", IsConnected = true, SupportsAudio = true }]);
        _display.DescribeTarget().Returns(RenderTarget.None);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        Assert.False(_renderer.LastRequest?.Target.MixesStems);
    }

    /// <summary>What to produce is the connected display's to say, including what the host itself
    /// has no way to know, such as wanting the words in the picture.</summary>
    [Fact]
    public async Task Load_AsksTheConnectedDisplayWhatItTakes()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.DescribeTarget().Returns(new RenderTarget { BurnLyrics = true });

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        Assert.True(_renderer.LastRequest?.Target.BurnLyrics);
    }

    /// <summary>A plugin's answer is guarded: one that cannot describe itself still gets the song.</summary>
    [Fact]
    public async Task Load_ADisplayThatThrowsDescribingItself_IsRenderedForNothingSpecial()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.DescribeTarget().Returns(_ => throw new InvalidOperationException("no idea"));

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        var target = _renderer.LastRequest?.Target;
        Assert.NotNull(target);
        Assert.False(target.MixesStems || target.BurnLyrics);
    }

    [Fact]
    public async Task SetLeadVolume_MovesTheStem_AndLeavesTheEncodeAlone()
    {
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetLeadVolumeAsync(55);

        var moved = LastBroadcast<SetStemVolumeCommand>();
        Assert.NotNull(moved);
        Assert.Equal(AudioTrackRole.Lead, moved.Role);
        Assert.Equal(55, moved.Volume);

        // The whole point: no ffmpeg, so the room hears the change with no hole in the song.
        Assert.False(await WaitForStreamsOpenedAsync(1));
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task SetLeadVolume_RebuildsTheStream_WhenNothingIsMixingForUs()
    {
        // The renderer answered with a stream rather than stems, so the levels are baked into it
        // and only a new encode can move them.
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetLeadVolumeAsync(55);

        Assert.True(await WaitForStreamsOpenedAsync(2));
        Assert.Null(LastBroadcast<SetStemVolumeCommand>());
    }

    /// <summary>The display's own answer decides: one that cannot ride the level still hears the
    /// new mix, because the host bakes it into a rebuilt stream.</summary>
    [Fact]
    public async Task SetLeadVolume_TheDisplayRefusesTheLevel_ReloadsItWithTheNewMix()
    {
        await StemsOnAReceiverAsync(ridesTheLevel: false);

        await _service.SetLeadVolumeAsync(55);

        await _display.Received(1).SetStemVolumeAsync(
            Arg.Is<StemLevel>(level => level.Role == AudioTrackRole.Lead && level.Volume == 55), Arg.Any<CancellationToken>());
        Assert.True(await WaitForDisplayLoadsAsync(2));
        Assert.Equal(55, _renderer.LastRequest?.Mix?.LeadVolume);
    }

    [Fact]
    public async Task SetLeadVolume_TheDisplayRidesTheLevel_ReloadsNothing()
    {
        await StemsOnAReceiverAsync(ridesTheLevel: true);

        await _service.SetLeadVolumeAsync(55);
        await Task.Delay(100);

        Assert.Equal(1, DisplayLoads());
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    // --- song volume: the file's level, remembered for the file ---

    [Fact]
    public async Task Load_TakesTheFilesRememberedSongVolume()
    {
        var (performance, media) = CreatePerformance();
        _songVolumeRows[media.Id] = 140;

        await _service.LoadAsync(performance, media);

        Assert.Equal(140, _service.SongVolume);
        Assert.Equal(140, _songVolumes.For(media.FilePath));
    }

    [Fact]
    public async Task Load_AFileNeverMoved_PlaysAtItsOwnLevel()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        Assert.Equal(100, _service.SongVolume);
    }

    /// <summary>The host's encode asks by the path it opens, so only the loaded file is touched.</summary>
    [Fact]
    public async Task Load_OnlyTheLoadedFile_PlaysAtItsLevel()
    {
        var (performance, media) = CreatePerformance();
        _songVolumeRows[media.Id] = 60;

        await _service.LoadAsync(performance, media);

        Assert.Equal(100, _songVolumes.For("/music/another.mp4"));
    }

    [Fact]
    public async Task SetSongVolume_RemembersItForTheFile_AndRebuildsTheStream()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetSongVolumeAsync(150);

        Assert.Equal(150, _service.SongVolume);
        Assert.Equal(150, _songVolumeRows[media.Id]);
        Assert.Equal(150, _songVolumes.For(media.FilePath));
        Assert.True(await WaitForStreamsOpenedAsync(2));
        Assert.Null(LastBroadcast<SetSongVolumeCommand>());
    }

    [Fact]
    public async Task SetSongVolume_BackTo100_ForgetsTheFilesRow()
    {
        var (performance, media) = CreatePerformance();
        _songVolumeRows[media.Id] = 140;
        await _service.LoadAsync(performance, media);

        await _service.SetSongVolumeAsync(100);

        Assert.False(_songVolumeRows.ContainsKey(media.Id));
    }

    [Theory]
    [InlineData(250, 200)]
    [InlineData(-10, 0)]
    public async Task SetSongVolume_IsHeldToItsRange(int asked, int expected)
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        await _service.SetSongVolumeAsync(asked);

        Assert.Equal(expected, _service.SongVolume);
    }

    /// <summary>The screen mixing the stems moves a gain: no new encode, no hole in the song.</summary>
    [Fact]
    public async Task SetSongVolume_OnAScreenMixingTheStems_MovesItThereAndRebuildsNothing()
    {
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetSongVolumeAsync(130);

        Assert.Equal(130, LastBroadcast<SetSongVolumeCommand>()?.Volume);
        Assert.False(await WaitForStreamsOpenedAsync(1));
        Assert.Equal(130, _songVolumeRows[media.Id]);
    }

    [Fact]
    public async Task Load_StemsOnTheScreen_CarryTheFilesSongVolume()
    {
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);
        var (performance, media) = CreatePerformance();
        _songVolumeRows[media.Id] = 70;

        await _service.LoadAsync(performance, media);

        Assert.Equal(70, LastBroadcast<LoadMediaCommand>()?.SongVolume);
    }

    /// <summary>An ad has no level of its own, and nothing is remembered for it.</summary>
    [Fact]
    public async Task AnAd_PlaysAtItsOwnLevel_AndTheSliderMovesNothing()
    {
        var (performance, media) = CreatePerformance();
        _songVolumeRows[media.Id] = 150;
        await _service.LoadAsync(performance, media);
        await _service.StopAsync();

        var ad = CreateAd();
        Assert.True(await _service.PlayAdAsync(ad));
        await _service.SetSongVolumeAsync(40);

        Assert.Equal(100, _service.SongVolume);
        Assert.Equal(100, _songVolumes.For(media.FilePath));
        Assert.False(_songVolumeRows.ContainsKey(ad.Id));
    }

    // --- a rebuild onto a rendition of the whole song ---

    /// <summary>Stems are the whole song from its zero, so a key change reopening onto them has to
    /// move the display to the playhead, or the song restarts from the top.</summary>
    [Fact]
    public async Task SetPitch_BackToTheWrittenKey_SeeksTheReopenedStemsToThePlayheadBeforePlaying()
    {
        await TransposedAt66SecondsAsync();

        await _service.SetPitchAsync(0);

        Assert.True(await WaitForBroadcastAsync<PlayCommand>());
        var sent = Broadcasts();
        var load = sent.FindIndex(c => c is LoadMediaCommand);
        var seek = sent.FindIndex(c => c is SeekCommand);
        var play = sent.FindIndex(c => c is PlayCommand);

        Assert.True(load >= 0 && seek > load && play > seek, $"sent {string.Join(", ", sent.Select(c => c.GetType().Name))}");
        Assert.Equal(TimeSpan.FromSeconds(66), ((SeekCommand)sent[seek]).Position);
    }

    /// <summary>Paused, the screen still has to sit at the playhead for the play that follows.</summary>
    [Fact]
    public async Task SetPitch_BackToTheWrittenKeyWhilePaused_SeeksWithoutPlaying()
    {
        await TransposedAt66SecondsAsync();
        await _service.PauseAsync();
        _screenServer.ClearReceivedCalls();

        await _service.SetPitchAsync(0);

        Assert.True(await WaitForBroadcastAsync<SeekCommand>(seek => seek.Position == TimeSpan.FromSeconds(66)));
        Assert.Null(LastBroadcast<PlayCommand>());
    }

    /// <summary>Stems at the written key, a stream cut at the playhead once transposed, as a
    /// stems format's renderer answers; left transposed at 66s with the calls cleared.</summary>
    private async Task TransposedAt66SecondsAsync()
    {
        var stems = new MediaRendition
        {
            Stems = [new StemSource(0, AudioTrackRole.Music, "http://host/media/stems/stem0.ogg", AudioMix.MaxVolume)],
            SeekableInPlace = true,
        };
        _renderer.Answer = request => request.Pitch == 0 && request.Tempo == 0
            ? stems
            : new MediaRendition { Url = $"http://host/media/cut-{request.StartOffset.TotalMilliseconds}/stream.m3u8", StartOffset = request.StartOffset };

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(66));
        await _service.SetPitchAsync(1);
        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>(load => load.StreamUrl?.Contains("/cut-") == true));
        Assert.True(await WaitForBroadcastAsync<PlayCommand>());
        await Task.Delay(50);
        _screenServer.ClearReceivedCalls();
    }

    /// <summary>A stream cut at the playhead already starts there; a seek would only add a hole.</summary>
    [Fact]
    public async Task SetPitch_ReopeningAStreamAtThePlayhead_SendsNoSeek()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(66));
        _screenServer.ClearReceivedCalls();

        await _service.SetPitchAsync(1);

        Assert.True(await WaitForBroadcastAsync<PlayCommand>());
        Assert.Null(LastBroadcast<SeekCommand>());
    }

    /// <summary>A display refusing a level forces the rebuild; onto stems, that lands at the playhead too.</summary>
    [Fact]
    public async Task SetLeadVolume_TheDisplayRefusesTheLevel_SeeksTheRebuiltStemsToThePlayhead()
    {
        await StemsOnAReceiverAsync(ridesTheLevel: false);
        await _service.SeekAsync(TimeSpan.FromSeconds(66));
        _display.ClearReceivedCalls();

        await _service.SetLeadVolumeAsync(55);

        Assert.True(await WaitForDisplayLoadsAsync(1));
        for (var i = 0; i < 100 && !_display.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDisplayProvider.PlayAsync)); i++)
            await Task.Delay(10);
        await _display.Received(1).SeekAsync(TimeSpan.FromSeconds(66), Arg.Any<CancellationToken>());
    }

    private List<IScreenCommand> Broadcasts()
        => [.. _screenServer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
            .Select(c => c.GetArguments().FirstOrDefault())
            .OfType<IScreenCommand>()];

    private async Task StemsOnAReceiverAsync(bool ridesTheLevel)
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.DescribeTarget().Returns(new RenderTarget { MixesStems = true });
        _display.SetStemVolumeAsync(Arg.Any<StemLevel>(), Arg.Any<CancellationToken>()).Returns(ridesTheLevel);
        TracksAre(AudioTrackRole.Music, AudioTrackRole.Lead);
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        Assert.Equal(1, DisplayLoads());
    }

    private int DisplayLoads()
        => _display.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDisplayProvider.LoadAsync));

    private async Task<bool> WaitForDisplayLoadsAsync(int count)
    {
        for (var i = 0; i < 100 && DisplayLoads() < count; i++) await Task.Delay(10);
        return DisplayLoads() >= count;
    }

    private TCommand? LastBroadcast<TCommand>() where TCommand : class, IScreenCommand
        => _screenServer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
            .Select(c => c.GetArguments().FirstOrDefault() as TCommand)
            .LastOrDefault(c => c is not null);

    /// <summary>The screen defines the clock, so its own id is what reports against it.</summary>
    private void RaiseScreenState(TimeSpan position, TimeSpan? sampledAgo = null)
        => _screenServer.StateReceived += Raise.EventWith(_screenServer, new ScreenStateReceivedEventArgs
        {
            ScreenId = "Screen 1",
            State = new ScreenPlaybackState
            {
                StreamUrl = "http://192.168.1.10:5251/media/abc123/stream.m3u8",
                IsPlaying = true,
                Position = position,
                SampledAtUtc = Now - (sampledAgo ?? TimeSpan.Zero),
            },
        });

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(10);
    }

    // The picture is drawn by the screens provider on hearing PlaybackChanged, which leaves the
    // broker's thread, so it lands a moment after the call that moved the program returns.
    private async Task<bool> WaitForBroadcastAsync<TCommand>(Func<TCommand, bool>? matches = null)
        where TCommand : IScreenCommand
    {
        for (var i = 0; i < 50; i++)
        {
            if (_screenServer.ReceivedCalls().Any(c =>
                    c.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync) &&
                    c.GetArguments().FirstOrDefault() is TCommand command &&
                    (matches?.Invoke(command) ?? true)))
                return true;

            await Task.Delay(10);
        }

        return false;
    }

    private void RaiseScreenConnected()
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns("Screen 1");
        connection.ConnectionId.Returns("conn-1");

        _screenServer.ScreenConnected += Raise.EventWith(
            _screenServer, new ScreenConnectionEventArgs { Connection = connection });
    }

    private void RaiseScreenDisconnected()
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns("Screen 1");
        connection.ConnectionId.Returns("conn-1");

        _screenServer.ScreenDisconnected += Raise.EventWith(
            _screenServer, new ScreenConnectionEventArgs { Connection = connection });
    }

    // The disconnect handler runs detached so it cannot deadlock the hub lock.
    // The loss handler pauses and only then rewinds, so waiting on Paused alone reads the
    // position in between.
    private async Task<bool> WaitForParkedAtStartAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            if (_service.State == PlaybackState.Paused && _service.Position == TimeSpan.Zero) return true;
            await Task.Delay(10);
        }

        return false;
    }

    private async Task<bool> WaitForStateAsync(PlaybackState expected)
    {
        for (var i = 0; i < 50; i++)
        {
            if (_service.State == expected) return true;
            await Task.Delay(10);
        }

        return false;
    }

    [Fact]
    public async Task StopAsync_BroadcastsConfiguredFadeDuration()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(80));

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.FromMilliseconds(80)));
    }

    /// <summary>Stops, then runs the fixture's clock through the fade the stop waits out.</summary>
    /// <remarks>Checked a tick short of the fade first, so a stop that ends early fails here.</remarks>
    private async Task StopThroughFadeAsync(PlaybackService service, TimeSpan fade)
    {
        var stop = service.StopAsync();

        _clock.Advance(fade - TimeSpan.FromTicks(1));
        Assert.False(stop.IsCompleted, "the stop finished before its fade ran out");
        Assert.Equal(PlaybackState.Stopping, service.State);

        _clock.Advance(TimeSpan.FromTicks(1));
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    // --- a display plugin that throws when asked what is connected ---

    /// <summary>Plays the song on a plugin display, then has that display throw on every read of its
    /// device list, as a plugin whose connection broke mid-song can.</summary>
    private async Task<Performance> PlayOnADisplayThatThenThrowsAsync(PlaybackService service, TimeSpan? duration = null)
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");

        var (performance, media) = CreatePerformance();
        if (duration is { } length) media.Duration = length;

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        Assert.Equal(PlaybackState.Playing, service.State);

        _display.Devices.Returns(_ => throw new InvalidOperationException("receiver connection broke"));
        return performance;
    }

    /// <summary>Left in Stopping, every later Stop returns at its first line and the song never ends.</summary>
    [Fact]
    public async Task StopAsync_TheDisplayThrowsOnARead_StillEndsTheSong()
    {
        var performance = await PlayOnADisplayThatThenThrowsAsync(_service);

        await _service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
    }

    /// <summary>The faded stop asks the display whether it can fade before anything else.</summary>
    [Fact]
    public async Task StopAsync_Faded_TheDisplayThrowsOnARead_StillEndsTheSong()
    {
        var fade = TimeSpan.FromSeconds(2);
        using var service = MakeService(fade);
        var performance = await PlayOnADisplayThatThenThrowsAsync(service);

        var stop = service.StopAsync();
        _clock.Advance(fade);
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, service.State);
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
    }

    /// <summary>The conclusion's claim is released only by the reset after it: a throw before that
    /// left the song Playing with every later conclusion refused.</summary>
    [Fact]
    public async Task ClockEnd_TheDisplayThrowsOnARead_StillConcludesTheSong()
    {
        var performance = await PlayOnADisplayThatThenThrowsAsync(_service, TimeSpan.FromMilliseconds(1));

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
    }

    // The host waits out the fade it asks for, so a receiver that cuts dead would otherwise buy
    // the room five seconds of silence before the queue moved on.
    [Fact]
    public async Task StopAsync_StopsInstantly_WhenNothingConnectedCanFade()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.Devices.Returns([new DisplayDevice
        {
            Id = "Living Room TV",
            Name = "Living Room TV",
            IsConnected = true,
            SupportsAudio = true,
            SupportsVideo = true,
            SupportsFade = false,
        }]);

        var service = MakeService(TimeSpan.FromSeconds(30));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        // The fade waits on the fixture's clock, which never moves here: a stop that waited any
        // of the thirty seconds could not finish at all.
        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        await _display.Received(1).StopAsync(TimeSpan.Zero, Arg.Any<CancellationToken>());
        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    /// <summary>A provider can report a connection before it has listed the device behind it.
    /// Over-waiting is a pause nobody hears; under-waiting cuts a song off mid-word.</summary>
    [Fact]
    public async Task StopAsync_KeepsTheFade_WhenTheConnectedDeviceIsNotListedYet()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("tv-1");
        _display.Devices.Returns([]);

        var service = MakeService(TimeSpan.FromMilliseconds(80));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(80));

        await _display.Received(1).StopAsync(TimeSpan.FromMilliseconds(80), Arg.Any<CancellationToken>());
    }

    // --- the venue's stop fade ---

    /// <summary>The fade is the selected venue's, read as the song loads.</summary>
    [Fact]
    public async Task StopAsync_FadesOverTheVenuesStopFade_AsReadAtLoad()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        _venue!.Settings.StopFadeSeconds = 0.3;
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(300));

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.FromMilliseconds(300)));
    }

    /// <summary>A venue saved (or another selected) mid-song says so, and the song's stop takes the
    /// new fade.</summary>
    [Fact]
    public async Task StopAsync_AVenueChangeMidSong_FadesOverTheNewStopFade()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        _venue!.Settings.StopFadeSeconds = 0.3;
        await _broker.PublishAsync(new SelectedVenueChanged());

        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(300));
    }

    /// <summary>Kept, not read per stop or per tick: until the venue says it changed, the fade read
    /// at load stands.</summary>
    [Fact]
    public async Task StopAsync_TheVenueEditedButNotAnnounced_KeepsTheFadeReadAtLoad()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        _venue!.Settings.StopFadeSeconds = 0.3;

        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(80));
    }

    /// <summary>A venue that never chose fades over five seconds, as App Settings always did.</summary>
    [Fact]
    public async Task StopAsync_AVenueThatNeverChose_FadesOverFiveSeconds()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        _venue!.Settings.StopFadeSeconds = null;
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await StopThroughFadeAsync(service, TimeSpan.FromSeconds(5));
    }

    /// <summary>With no venue selected the song still fades as it always did.</summary>
    [Fact]
    public async Task StopAsync_WithNoVenueSelected_FadesOverFiveSeconds()
    {
        _venue = null;
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await StopThroughFadeAsync(service, TimeSpan.FromSeconds(5));
    }

    /// <summary>An ad stopped before any song loaded fades over the venue's fade too: it is read
    /// when the service starts, not first at a load.</summary>
    [Fact]
    public async Task StopAsync_AnAdBeforeAnySong_FadesOverTheVenuesStopFade()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(300));
        await service.PlayAdAsync(new AdPlayback { Visual = CreateAd(), Duration = TimeSpan.FromSeconds(30) });

        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(300));
    }

    /// <summary>The ending is checked twice a second all night, so the fade it measures by is never
    /// a venue read.</summary>
    [Fact]
    public async Task Ticks_NeverReadTheVenue()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));
        _venuesService.ClearReceivedCalls();

        await PlayToAsync(service, TimeSpan.FromSeconds(20));
        await PlayToAsync(service, TimeSpan.FromSeconds(56));

        await _venuesService.DidNotReceive().ReadSelectedVenueAsync();
    }

    /// <summary>The singer break crossfade starts one of the venue's fades before the end, so a
    /// longer fade saved mid-song brings the bed in earlier.</summary>
    [Fact]
    public async Task Crossfade_ALongerFadeSavedMidSong_BringsTheBedInThatMuchEarlier()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));
        _venue!.Settings.StopFadeSeconds = 10;
        await _broker.PublishAsync(new SelectedVenueChanged());

        await PlayToAsync(service, TimeSpan.FromSeconds(49.5));
        Assert.Equal(0, Restores());

        await PlayToAsync(service, TimeSpan.FromSeconds(50));
        await WaitUntilAsync(() => Restores() == 1);
    }

    /// <summary>A screen owns its mixer, so the fade it was asked for is still honoured.</summary>
    [Fact]
    public async Task StopAsync_KeepsTheFade_WhenAScreenIsCarryingTheSong()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(80));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await StopThroughFadeAsync(service, TimeSpan.FromMilliseconds(80));

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.FromMilliseconds(80)));
    }

    [Fact]
    public async Task StopAsync_BroadcastsZeroFadeDuration_WhenFadeDisabled()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.Zero));
    }

    [Fact]
    public async Task StopAsync_FromPaused_DoesNotFade()
    {
        var service = MakeService(TimeSpan.FromSeconds(5));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.PauseAsync();

        // A paused screen has no frames to fade, so this must not stall for the fade duration.
        var stop = service.StopAsync();
        await stop.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(PlaybackState.Stopped, service.State);
        Assert.Null(service.CurrentMedia);
    }

    [Fact]
    public async Task StopAsync_FromPaused_BroadcastsZeroFadeDuration()
    {
        var service = MakeService(TimeSpan.FromSeconds(5));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.PauseAsync();

        await service.StopAsync();

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.Zero));
    }

    [Fact]
    public async Task StopAsync_FromStopped_DoesNotFade()
    {
        var service = MakeService(TimeSpan.FromSeconds(5));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);

        var stop = service.StopAsync();
        await stop.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    [Fact]
    public async Task StopAsync_EntersStoppingAndKeepsMediaVisible_WhileFading()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(400));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        var stop = service.StopAsync();

        // The fade is still running, so the panel must still have something to render.
        Assert.Equal(PlaybackState.Stopping, service.State);
        Assert.Same(media, service.CurrentMedia);
        Assert.Same(performance, service.CurrentPerformance);
        Assert.Equal(TimeSpan.FromMilliseconds(400), service.StopFadeDuration);

        // Still fading a tick before the end, then gone at it.
        _clock.Advance(TimeSpan.FromMilliseconds(400) - TimeSpan.FromTicks(1));
        Assert.Equal(PlaybackState.Stopping, service.State);
        Assert.Same(media, service.CurrentMedia);
        Assert.False(stop.IsCompleted);

        _clock.Advance(TimeSpan.FromTicks(1));
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, service.State);
        Assert.Null(service.CurrentMedia);
        Assert.Null(service.StopFadeDuration);
    }

    [Fact]
    public async Task StopAsync_AnnouncesPlaybackChanged_WhenEnteringStopping()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(200));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        var changes = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => changes++);

        var stop = service.StopAsync();

        // The UI needs a render before the fade finishes, not just after.
        Assert.Equal(1, changes);

        _clock.Advance(TimeSpan.FromMilliseconds(200));
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task StopAsync_IsIgnored_WhenAlreadyStopping()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(200));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        var first = service.StopAsync();
        // Not awaited before the clock moves: a second stop that was not ignored would wait too.
        var second = service.StopAsync();

        _clock.Advance(TimeSpan.FromMilliseconds(200));
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<StopCommand>());
    }

    [Fact]
    public async Task PlayAsync_DuringFade_CancelsTheStopCompletion()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(300));
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        var stop = service.StopAsync();
        Assert.Equal(PlaybackState.Stopping, service.State);

        await service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        // Resuming mid-fade must not let the pending stop tear the performance down afterwards.
        Assert.Equal(PlaybackState.Playing, service.State);
        Assert.Same(media, service.CurrentMedia);
        Assert.Null(service.StopFadeDuration);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());
    }

    /// <summary>Stop, resume, stop again: the first stop's deadline passing must not end the second's fade.</summary>
    [Fact]
    public async Task StopAsync_AfterAResumedStop_RunsItsOwnFadeOut()
    {
        using var service = MakeService(TimeSpan.FromSeconds(5));
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        var first = service.StopAsync();
        _clock.Advance(TimeSpan.FromSeconds(1));
        await service.PlayAsync();
        _clock.Advance(TimeSpan.FromSeconds(2));
        var second = service.StopAsync();

        // The first stop's deadline: two seconds into the second fade.
        _clock.Advance(TimeSpan.FromSeconds(2));
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopping, service.State);
        Assert.Same(media, service.CurrentMedia);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());

        // The second fade runs its full five seconds, not a tick less.
        _clock.Advance(TimeSpan.FromSeconds(3) - TimeSpan.FromTicks(1));
        Assert.False(second.IsCompleted);
        Assert.Equal(PlaybackState.Stopping, service.State);

        _clock.Advance(TimeSpan.FromTicks(1));
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, service.State);
        Assert.Null(service.CurrentMedia);
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
    }

    [Fact]
    public async Task PauseAsync_BroadcastsPauseCommand()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.PauseAsync();

        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PauseCommand>());
    }

    [Fact]
    public async Task TickAsync_AdvancesPosition()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        await _service.TickAsync();

        Assert.Equal(TimeSpan.FromMilliseconds(10), _service.Position);
    }

    [Fact]
    public async Task TickAsync_AtAnotherTempo_AdvancesBySongTime()
    {
        var (performance, media) = CreatePerformance();
        performance.Tempo = 50;
        media.Duration = TimeSpan.FromHours(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(100));

        await _service.TickAsync();

        // 100ms of wall time at 1.5x is 150ms of song.
        Assert.Equal(TimeSpan.FromMilliseconds(150), _service.Position);
    }

    [Fact]
    public async Task TickAsync_EndsPlayback_WhenDurationExceeded()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        await _service.TickAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        await _performanceService.Received().DequeueAsync(performance.SingerId, performance.Id);
    }

    // --- a concluded song leaves the screen ---

    /// <summary>A song that played out comes down as a stop does, or its last frame stays up.</summary>
    [Fact]
    public async Task SongEnded_StopsTheScreenWithoutAFade()
    {
        // A venue that fades its stops: the song ending is not one.
        using var service = MakeService(TimeSpan.FromSeconds(5));
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        var loaded = LastBroadcast<LoadMediaCommand>()?.StreamUrl;
        _screenServer.ClearReceivedCalls();

        RaiseScreenEnded(streamUrl: loaded);

        Assert.True(await WaitForBroadcastAsync<StopCommand>());
        Assert.All(Broadcasts().OfType<StopCommand>(), stop => Assert.Equal(TimeSpan.Zero, stop.FadeDuration));
    }

    [Fact]
    public async Task TickAsync_RunningTheSongOut_StopsTheScreenWithoutAFade()
    {
        await PlayingAsync(TimeSpan.FromMilliseconds(1));
        _clock.Advance(TimeSpan.FromMilliseconds(5));
        _screenServer.ClearReceivedCalls();

        await _service.TickAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.True(await WaitForBroadcastAsync<StopCommand>(stop => stop.FadeDuration == TimeSpan.Zero));
    }

    /// <summary>The stop goes out before the gap is filled, or it would take down the ad filling it.</summary>
    [Fact]
    public async Task SongEnded_StopsTheScreenBeforeTheGapIsFilled()
    {
        var stopsBeforeTheGap = -1;
        _service.PerformanceEnded += (_, _) => stopsBeforeTheGap = Broadcasts().Count(c => c is StopCommand);
        await PlayingAsync();
        var loaded = LastBroadcast<LoadMediaCommand>()?.StreamUrl;
        _screenServer.ClearReceivedCalls();

        RaiseScreenEnded(streamUrl: loaded);
        await WaitForAsync(() => stopsBeforeTheGap >= 0);

        Assert.Equal(1, stopsBeforeTheGap);
    }

    // --- the playhead waits for the display to start ---

    /// <summary>A display still fetching the song plays nothing yet; a clock running meanwhile
    /// shows seconds the room has not heard, then jumps back.</summary>
    [Fact]
    public async Task PlayAsync_BeforeTheDisplayReportsPlaying_HoldsTheClock()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        time.Advance(TimeSpan.FromMilliseconds(30));
        await service.TickAsync();

        Assert.Equal(TimeSpan.Zero, service.Position);
        Assert.Equal(PlaybackState.Playing, service.State);
    }

    [Fact]
    public async Task PlayAsync_OnceTheDisplayReportsPlaying_RunsTheClock()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        time.Advance(TimeSpan.FromMilliseconds(20));

        RaiseScreenReport(position: TimeSpan.Zero, sampledAtUtc: time.GetUtcNow().UtcDateTime);
        time.Advance(TimeSpan.FromMilliseconds(50));
        await service.TickAsync();

        // The 20ms before the report were held; only the 50ms after it run.
        Assert.Equal(TimeSpan.FromMilliseconds(50), service.Position);
    }

    /// <summary>A report sampled before the play is the old stream still sounding, not this start.</summary>
    [Fact]
    public async Task PlayAsync_AReportSampledBeforeThePlay_KeepsHolding()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        RaiseScreenReport(position: TimeSpan.FromSeconds(40), sampledAtUtc: time.GetUtcNow().UtcDateTime.AddSeconds(-1));
        time.Advance(TimeSpan.FromMilliseconds(30));
        await service.TickAsync();

        Assert.Equal(TimeSpan.Zero, service.Position);
    }

    /// <summary>A rebuild reloads the display, which plays nothing until the new stream has sound.</summary>
    [Fact]
    public async Task Reopen_HoldsTheClockUntilTheDisplayReportsPlayingAgain()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.SeekAsync(TimeSpan.FromSeconds(60));
        RaiseScreenReport(position: TimeSpan.FromSeconds(60), sampledAtUtc: time.GetUtcNow().UtcDateTime);

        await service.SetPitchAsync(1);
        Assert.True(await WaitForStreamsOpenedAsync(2));
        Assert.True(await WaitForBroadcastAsync<PlayCommand>(_ => Broadcasts().OfType<PlayCommand>().Count() >= 2));
        time.Advance(TimeSpan.FromMilliseconds(50));
        await service.TickAsync();

        Assert.Equal(TimeSpan.FromSeconds(60), service.Position);
    }

    /// <summary>A display that never reports must not freeze the song forever.</summary>
    [Fact]
    public async Task PlayAsync_TheDisplayNeverReports_RunsTheClockAfterTheTimeout()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromMilliseconds(20), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        time.Advance(TimeSpan.FromMilliseconds(40));
        await service.TickAsync();

        // Run from the play, not from the timeout: the room has been hearing it all along.
        Assert.Equal(TimeSpan.FromMilliseconds(40), service.Position);
    }

    // --- asking a silent screen to play again ---

    private int PlaysSent() => Broadcasts().OfType<PlayCommand>().Count();

    private async Task<PlaybackService> PlayingWithNoWordFromTheScreenAsync(FakeTimeProvider time)
    {
        var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        return service;
    }

    /// <summary>The screen was told to play and has said nothing since: halfway through the wait it
    /// is told again, once, and the log says so. A screen whose start was lost (a refused play, a
    /// stalled output) starts on that second play rather than sitting silent under a running bar.</summary>
    [Fact]
    public async Task PlayAsync_TheScreenSaysNothingForHalfTheWait_IsAskedToPlayAgainOnce()
    {
        var time = new FakeTimeProvider();
        using var service = await PlayingWithNoWordFromTheScreenAsync(time);
        Assert.Equal(1, PlaysSent());

        time.Advance(TimeSpan.FromSeconds(7));
        await service.TickAsync();
        Assert.Equal(1, PlaysSent());

        time.Advance(TimeSpan.FromSeconds(0.5));
        await service.TickAsync();
        Assert.Equal(2, PlaysSent());
        Assert.True(_logger.HasEntry(LogLevel.Warning, "asking it to play again"));

        time.Advance(TimeSpan.FromSeconds(1));
        await service.TickAsync();
        Assert.Equal(2, PlaysSent());
        Assert.Equal(TimeSpan.Zero, service.Position);
    }

    [Fact]
    public async Task PlayAsync_TheScreenStartsInTime_IsNeverAskedAgain()
    {
        var time = new FakeTimeProvider();
        using var service = await PlayingWithNoWordFromTheScreenAsync(time);
        time.Advance(TimeSpan.FromSeconds(1));
        RaiseScreenReport(position: TimeSpan.Zero, sampledAtUtc: time.GetUtcNow().UtcDateTime);

        time.Advance(TimeSpan.FromSeconds(20));
        await service.TickAsync();

        Assert.Equal(1, PlaysSent());
        Assert.False(_logger.HasEntry(LogLevel.Warning, "asking it to play again"));
    }

    /// <summary>Holding the song in a lead-in is the screen answering, however long the grace.</summary>
    [Fact]
    public async Task PlayAsync_TheScreenHoldsALeadIn_IsNeverAskedAgain()
    {
        var time = new FakeTimeProvider();
        using var service = await PlayingWithNoWordFromTheScreenAsync(time);
        time.Advance(TimeSpan.FromSeconds(1));
        RaiseScreenReport(isHolding: true, position: TimeSpan.Zero, sampledAtUtc: time.GetUtcNow().UtcDateTime);

        time.Advance(TimeSpan.FromSeconds(20));
        await service.TickAsync();

        Assert.Equal(1, PlaysSent());
        Assert.Equal(TimeSpan.Zero, service.Position);
    }

    /// <summary>Still nothing by the end of the wait: the clock runs as it always did, and now the log
    /// says the screen never confirmed, which is what a host's stalled song looks like afterwards.</summary>
    [Fact]
    public async Task PlayAsync_TheScreenSaysNothingForTheWholeWait_RunsTheClockAndSaysSo()
    {
        var time = new FakeTimeProvider();
        using var service = await PlayingWithNoWordFromTheScreenAsync(time);
        time.Advance(TimeSpan.FromSeconds(7.5));
        await service.TickAsync();

        time.Advance(TimeSpan.FromSeconds(7.5));
        await service.TickAsync();
        Assert.True(_logger.HasEntry(LogLevel.Warning, "running the clock without it"));

        time.Advance(TimeSpan.FromSeconds(2));
        await service.TickAsync();
        // Credited from the tick before the wait ran out, as it always was.
        Assert.Equal(TimeSpan.FromSeconds(9.5), service.Position);
        Assert.Equal(2, PlaysSent());
    }

    /// <summary>Paused before the screen answered: nothing ticks while paused, so nothing is resent
    /// over the host's pause.</summary>
    [Fact]
    public async Task PlayAsync_PausedBeforeTheScreenAnswered_IsNotAskedAgain()
    {
        var time = new FakeTimeProvider();
        using var service = await PlayingWithNoWordFromTheScreenAsync(time);
        time.Advance(TimeSpan.FromSeconds(1));
        await service.PauseAsync();

        time.Advance(TimeSpan.FromSeconds(10));
        await service.TickAsync();

        Assert.Equal(1, PlaysSent());
    }

    /// <summary>Stopped with a fade before the screen answered: the clock still ticks through the
    /// fade, and a play sent then would bring back the song the host is fading out.</summary>
    [Fact]
    public async Task PlayAsync_StoppingBeforeTheScreenAnswered_IsNotAskedAgain()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.FromSeconds(30), displayStartTimeout: TimeSpan.FromSeconds(15), time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        time.Advance(TimeSpan.FromSeconds(1));

        _ = service.StopAsync();
        await WaitForAsync(() => service.State == PlaybackState.Stopping);
        time.Advance(TimeSpan.FromSeconds(7));
        await service.TickAsync();

        Assert.Equal(1, PlaysSent());
        Assert.False(_logger.HasEntry(LogLevel.Warning, "asking it to play again"));
    }

    /// <summary>A resume is a play of its own, with its own wait and its own one ask.</summary>
    [Fact]
    public async Task Resume_TheScreenSaysNothing_IsAskedAgainOnce()
    {
        var time = new FakeTimeProvider();
        using var service = await PlayingWithNoWordFromTheScreenAsync(time);
        RaiseScreenReport(position: TimeSpan.Zero, sampledAtUtc: time.GetUtcNow().UtcDateTime);
        time.Advance(TimeSpan.FromSeconds(3));
        await service.PauseAsync();
        time.Advance(TimeSpan.FromSeconds(3));
        await service.PlayAsync();
        Assert.Equal(2, PlaysSent());

        time.Advance(TimeSpan.FromSeconds(8));
        await service.TickAsync();

        Assert.Equal(3, PlaysSent());
    }

    // --- crossfading into break music ---

    private static readonly TimeSpan Fade = TimeSpan.FromSeconds(5);

    private async Task<(PlaybackService Service, Performance Performance)> SingingWithCrossfadeAsync(
        bool crossfade = true, int outroStopSeconds = 0, TimeSpan? length = null, double? wordsEndAt = null)
    {
        var service = MakeService(Fade, outroStopSeconds: outroStopSeconds, crossfadeIntoBreakMusic: crossfade);
        var (performance, media) = wordsEndAt is { } end ? SongWhoseWordsEndAt(end)
            : outroStopSeconds > 0 ? SongWhoseWordsEndAtTen() : CreatePerformance();
        media.Duration = length ?? TimeSpan.FromMinutes(4);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        _breakMusic.ClearReceivedCalls();
        return (service, performance);
    }

    private int Restores() => _breakMusic.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IBreakMusicService.RestoreAsync));
    private int Suspends() => _breakMusic.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IBreakMusicService.SuspendAsync));

    /// <summary>Off, the bed waits for the song to be gone, as it always has.</summary>
    [Fact]
    public async Task Crossfade_Off_BringsTheBedBackOnlyOnceTheFadeIsOver()
    {
        var (service, _) = await SingingWithCrossfadeAsync(crossfade: false);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await service.TickAsync();

        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        Assert.Equal(0, Restores());

        _clock.Advance(Fade);
        await stop;
        Assert.Equal(1, Restores());
    }

    /// <summary>A venue setting: switched on and saved mid-song, it applies to that song's ending.</summary>
    [Fact]
    public async Task Crossfade_VenueTurnsItOnMidSong_TheEndingCrossfades()
    {
        var (service, _) = await SingingWithCrossfadeAsync(crossfade: false);
        VenueCrossfades(true);
        await _broker.PublishAsync(new SelectedVenueChanged());

        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        await WaitUntilAsync(() => Restores() == 1);

        Assert.Equal(PlaybackState.Stopping, service.State);
        _clock.Advance(Fade);
        await stop;
    }

    /// <summary>Switched to a venue without it mid-song, the bed waits for the song to be gone.</summary>
    [Fact]
    public async Task Crossfade_VenueTurnsItOffMidSong_TheBedWaits()
    {
        var (service, _) = await SingingWithCrossfadeAsync();
        VenueCrossfades(false);
        await _broker.PublishAsync(new SelectedVenueChanged());

        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        await Task.Delay(100);
        Assert.Equal(0, Restores());

        _clock.Advance(Fade);
        await stop;
        Assert.Equal(1, Restores());
    }

    /// <summary>On, Stop starts the bed as the song starts to fade, so the two overlap for the fade.</summary>
    [Fact]
    public async Task Crossfade_Stop_BringsTheBedInAsTheSongStartsToFade()
    {
        var (service, _) = await SingingWithCrossfadeAsync();

        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        await WaitUntilAsync(() => Restores() == 1);

        Assert.Equal(PlaybackState.Stopping, service.State);
        _clock.Advance(Fade);
        await stop;
    }

    /// <summary>The song's end still runs its usual restore, but only once the early one has finished
    /// starting the bed, so the bed is never started twice over.</summary>
    [Fact]
    public async Task Crossfade_TheSongsEnd_WaitsForTheBedAlreadyComingIn()
    {
        var (service, _) = await SingingWithCrossfadeAsync();
        var comingIn = new TaskCompletionSource();
        _breakMusic.RestoreAsync(Arg.Any<CancellationToken>()).Returns(_ => comingIn.Task, _ => Task.CompletedTask);

        var stop = service.StopAsync();
        await WaitUntilAsync(() => Restores() == 1);
        _clock.Advance(Fade);
        await Task.Delay(100);
        Assert.Equal(1, Restores());
        Assert.False(stop.IsCompleted);

        comingIn.SetResult();
        await stop;
        Assert.Equal(2, Restores());
    }

    /// <summary>An ad due in the gap keeps today's order: the ad, then the bed.</summary>
    [Fact]
    public async Task Crossfade_AnAdDueAfterTheSong_LeavesTheBedForAfterTheAd()
    {
        var (service, performance) = await SingingWithCrossfadeAsync();
        Guid? askedAbout = null;
        _adForecast.AnswerWith(id => { askedAbout = id; return Task.FromResult(true); });

        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        await Task.Delay(100);

        Assert.Equal(0, Restores());
        Assert.Equal(performance.Id, askedAbout);
        _clock.Advance(Fade);
        await stop;
    }

    /// <summary>The outro stop is a stop like any other.</summary>
    [Fact]
    public async Task Crossfade_TheOutroStop_BringsTheBedInAsItFades()
    {
        var (service, _) = await SingingWithCrossfadeAsync(outroStopSeconds: 2);

        await PlayToAsync(service, TimeSpan.FromSeconds(12), settle: false);
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);

        await WaitUntilAsync(() => Restores() == 1);
    }

    /// <summary>A song played to its last note: the bed comes in one fade before the end.</summary>
    [Fact]
    public async Task Crossfade_ASongPlayedToItsEnd_BringsTheBedInOneFadeBeforeTheEnd()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));

        await PlayToAsync(service, TimeSpan.FromSeconds(54.5));
        Assert.Equal(0, Restores());

        await PlayToAsync(service, TimeSpan.FromSeconds(55));
        await WaitUntilAsync(() => Restores() == 1);

        // Once per song, however many ticks the ending takes.
        await PlayToAsync(service, TimeSpan.FromSeconds(57));
        await PlayToAsync(service, TimeSpan.FromSeconds(59));
        Assert.Equal(1, Restores());
        Assert.Equal(PlaybackState.Playing, service.State);
    }

    // A song sung right up to its end (AJR's "Karma"): the bed came in over the last line. It now
    // waits for the last word too, so it comes in at whichever is later.

    /// <summary>Words sung into the last fade: the bed waits for the last word, then comes in.</summary>
    [Fact]
    public async Task Crossfade_WordsSungIntoTheLastFade_TheBedWaitsForTheLastWord()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60), wordsEndAt: 58);

        await PlayToAsync(service, TimeSpan.FromSeconds(55));
        await PlayToAsync(service, TimeSpan.FromSeconds(57.5));
        Assert.Equal(0, Restores());

        await PlayToAsync(service, TimeSpan.FromSeconds(58));
        await WaitUntilAsync(() => Restores() == 1);
        Assert.Equal(PlaybackState.Playing, service.State);
    }

    /// <summary>Words that end well before it: the bed comes in one fade before the end, as before. The
    /// words are read for the crossfade alone, with the outro stop off.</summary>
    [Fact]
    public async Task Crossfade_WordsEndingBeforeTheLastFade_ComeInOneFadeBeforeTheEnd()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60), wordsEndAt: 10);

        await PlayToAsync(service, TimeSpan.FromSeconds(54.5));
        Assert.Equal(0, Restores());

        await PlayToAsync(service, TimeSpan.FromSeconds(55));
        await WaitUntilAsync(() => Restores() == 1);
        await _timedLyrics.Received().GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Sung to the very last second: no bed under the song at all; it follows the song.</summary>
    [Fact]
    public async Task Crossfade_WordsSungToTheVeryEnd_NoBedUnderTheSong()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60), wordsEndAt: 60);

        await PlayToAsync(service, TimeSpan.FromSeconds(55));
        await PlayToAsync(service, TimeSpan.FromSeconds(59.5));

        Assert.Equal(0, Restores());
    }

    /// <summary>Switched on mid-song: the song's words are read then, and the bed still waits for them.</summary>
    [Fact]
    public async Task Crossfade_VenueTurnsItOnMidSong_StillWaitsForTheLastWord()
    {
        var (service, _) = await SingingWithCrossfadeAsync(crossfade: false, length: TimeSpan.FromSeconds(60), wordsEndAt: 58);
        VenueCrossfades(true);
        await _broker.PublishAsync(new SelectedVenueChanged());

        await PlayToAsync(service, TimeSpan.FromSeconds(30));
        await service.LastWordReading;
        await PlayToAsync(service, TimeSpan.FromSeconds(56));
        Assert.Equal(0, Restores());

        await PlayToAsync(service, TimeSpan.FromSeconds(58));
        await WaitUntilAsync(() => Restores() == 1);
    }

    /// <summary>The lyrics offset moves the last word: with only the crossfade on, the bed goes by
    /// where the room now sees it.</summary>
    [Fact]
    public async Task Crossfade_OffsetMovesTheLastWordEarlier_TheBedGoesByTheNewOne()
    {
        var (service, performance) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60), wordsEndAt: 58);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(WordsEndingAt(50));

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());
        await PlayToAsync(service, TimeSpan.FromSeconds(55));

        await WaitUntilAsync(() => Restores() == 1);
    }

    /// <summary>Switched on near the end, while the words are still being read: the bed waits for the
    /// read rather than taking "no words" for an answer.</summary>
    [Fact]
    public async Task Crossfade_TurnedOnWhileTheWordsAreStillBeingRead_WaitsForThem()
    {
        var (service, _) = await SingingWithCrossfadeAsync(crossfade: false, length: TimeSpan.FromSeconds(60), wordsEndAt: 58);
        VenueCrossfades(true);
        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        // Only now: the venue change itself reads the words too, for the screen.
        var words = new TaskCompletionSource<TimedLyrics?>();
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(words.Task);

        await PlayToAsync(service, TimeSpan.FromSeconds(55)).WaitAsync(TimeSpan.FromSeconds(5));
        await PlayToAsync(service, TimeSpan.FromSeconds(56)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, Restores());

        words.SetResult(WordsEndingAt(58));
        await service.LastWordReading.WaitAsync(TimeSpan.FromSeconds(5));
        await PlayToAsync(service, TimeSpan.FromSeconds(57)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, Restores());
        await PlayToAsync(service, TimeSpan.FromSeconds(58)).WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => Restores() == 1);
    }

    /// <summary>The host pressing Stop meant to end it: the bed comes in at once, words or not.</summary>
    [Fact]
    public async Task Crossfade_StopBeforeTheLastWord_StillBringsTheBedInAtOnce()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60), wordsEndAt: 58);
        await PlayToAsync(service, TimeSpan.FromSeconds(30));

        var stop = service.StopAsync();
        await WaitUntilAsync(() => Restores() == 1);

        Assert.Equal(PlaybackState.Stopping, service.State);
        _clock.Advance(Fade);
        await stop;
    }

    /// <summary>A stop with no fade (paused first) has nothing to cross: the bed comes back after, as before.</summary>
    [Fact]
    public async Task Crossfade_AStopWithNoFade_BringsTheBedBackAfterAsBefore()
    {
        var (service, _) = await SingingWithCrossfadeAsync();
        await service.PauseAsync();
        _breakMusic.ClearReceivedCalls();

        await service.StopAsync();

        Assert.Equal(1, Restores());
        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    /// <summary>Play pressed during the fade keeps the song: the bed that came in goes back down.</summary>
    [Fact]
    public async Task Crossfade_PlayDuringTheFade_PutsTheBedBackDown()
    {
        var (service, _) = await SingingWithCrossfadeAsync();
        var stop = service.StopAsync();
        await WaitUntilAsync(() => Restores() == 1);

        await service.PlayAsync();

        await WaitUntilAsync(() => Suspends() == 1);
        Assert.Equal(PlaybackState.Playing, service.State);
        _clock.Advance(Fade);
        await stop;
        Assert.Equal(1, Restores());
    }

    /// <summary>The next singer started during the fade: the bed already starting is let finish, then
    /// put down for the new song, so it never ends up playing under it.</summary>
    [Fact]
    public async Task Crossfade_NextSongLoadedDuringTheFade_PutsTheBedDownAfterItHasCome()
    {
        var (service, _) = await SingingWithCrossfadeAsync();
        var comingIn = new TaskCompletionSource();
        var order = new List<string>();
        _breakMusic.RestoreAsync(Arg.Any<CancellationToken>()).Returns(_ => { order.Add("restore"); return comingIn.Task; }, _ => { order.Add("restore"); return Task.CompletedTask; });
        _breakMusic.SuspendAsync(Arg.Any<CancellationToken>()).Returns(_ => { order.Add("suspend"); return Task.CompletedTask; });

        var stop = service.StopAsync();
        await WaitUntilAsync(() => Restores() == 1);
        var (next, nextMedia) = CreatePerformance();
        var load = service.LoadAsync(next, nextMedia);
        await Task.Delay(100);
        Assert.DoesNotContain("suspend", order);

        comingIn.SetResult();
        await load;
        _clock.Advance(Fade);
        await stop;

        Assert.Equal("restore", order[0]);
        Assert.Equal("suspend", order[1]);
        Assert.Equal(1, order.Count(o => o == "restore"));
    }

    /// <summary>Scrubbed back out of a song's ending: the song goes on, so the bed goes back down, and
    /// comes in again when the ending is reached a second time.</summary>
    [Fact]
    public async Task Crossfade_SeekingBackOutOfTheEnding_PutsTheBedBackDown()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));
        await PlayToAsync(service, TimeSpan.FromSeconds(56));
        await WaitUntilAsync(() => Restores() == 1);

        await service.SeekAsync(TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => Suspends() == 1);

        await PlayToAsync(service, TimeSpan.FromSeconds(56));
        await WaitUntilAsync(() => Restores() == 2);
    }

    /// <summary>Paused in the ending: the room is waiting on the song, not into the break.</summary>
    [Fact]
    public async Task Crossfade_PausedInTheEnding_PutsTheBedBackDown()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));
        await PlayToAsync(service, TimeSpan.FromSeconds(56));
        await WaitUntilAsync(() => Restores() == 1);

        await service.PauseAsync();

        await WaitUntilAsync(() => Suspends() == 1);
    }

    /// <summary>A pause anywhere else in the song has no bed to call back: break music is left as it is.</summary>
    [Fact]
    public async Task Crossfade_PausedMidSong_LeavesBreakMusicAlone()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));
        await PlayToAsync(service, TimeSpan.FromSeconds(20));

        await service.PauseAsync();
        await service.PlayAsync();
        await service.SeekAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, Suspends());
        Assert.Equal(0, Restores());
    }

    /// <summary>With an ad due, nothing came in under the fade, so keeping the song has nothing to put down.</summary>
    [Fact]
    public async Task Crossfade_AnAdDue_PlayDuringTheFade_LeavesBreakMusicAlone()
    {
        var (service, _) = await SingingWithCrossfadeAsync();
        _adForecast.AnswerWith(_ => Task.FromResult(true));
        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        await Task.Delay(100);

        await service.PlayAsync();
        await Task.Delay(100);

        Assert.Equal(0, Suspends());
        _clock.Advance(Fade);
        await stop;
    }

    /// <summary>A seek within the ending keeps the bed coming in: the song is still ending.</summary>
    [Fact]
    public async Task Crossfade_SeekingWithinTheEnding_LeavesTheBedComingIn()
    {
        var (service, _) = await SingingWithCrossfadeAsync(length: TimeSpan.FromSeconds(60));
        await PlayToAsync(service, TimeSpan.FromSeconds(56));
        await WaitUntilAsync(() => Restores() == 1);

        await service.SeekAsync(TimeSpan.FromSeconds(57));
        await Task.Delay(100);

        Assert.Equal(0, Suspends());
    }

    /// <summary>An ad ending is not a singer's song: its bed comes back after it, as before.</summary>
    [Fact]
    public async Task Crossfade_AnAdStopped_BringsTheBedBackAfterAsBefore()
    {
        var service = MakeService(Fade, crossfadeIntoBreakMusic: true);
        await service.PlayAdAsync(new AdPlayback { Visual = CreateAd(), Duration = TimeSpan.FromSeconds(30) });
        _breakMusic.ClearReceivedCalls();

        var stop = service.StopAsync();
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        await Task.Delay(100);
        Assert.Equal(0, Restores());

        _clock.Advance(Fade);
        await stop;
    }

    // --- a screen that goes silent mid-song ---

    /// <summary>Moves the host's clock on by <paramref name="by"/>, the screen reporting the song
    /// playing at each second when <paramref name="screenReports"/> is set, and runs a tick after each.</summary>
    /// <remarks>The clock's own timer ticks inside each advance, before that second's report, so a
    /// quiet stretch of N seconds here reaches N + 1 seconds without a report.</remarks>
    private async Task RunSongAsync(TimeSpan by, bool screenReports, PlaybackService? service = null)
    {
        service ??= _service;
        for (var elapsed = TimeSpan.Zero; elapsed < by; elapsed += TimeSpan.FromSeconds(1))
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (screenReports) RaiseScreenReport(position: service.Position);
            await service.TickAsync();
        }

        await ConclusionsAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    private void AssertNotStoppedForSilence(Performance performance)
    {
        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Same(performance, _service.CurrentPerformance);
        _flash.DidNotReceive().Show(Arg.Is<string>(s => s.Contains("Lost the screen")), Arg.Any<FlashType>());
    }

    /// <summary>A normal night: the screen reports every second through a long song, which plays on.</summary>
    [Fact]
    public async Task ScreenSilence_AScreenReportingEverySecond_NeverStopsALongSong()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));

        await RunSongAsync(TimeSpan.FromMinutes(10), screenReports: true);

        AssertNotStoppedForSilence(performance);
    }

    /// <summary>A screen page that died stops reporting; the song is stopped the way Stop does it
    /// (dequeued, break music back), the host is told, and it is not started again.</summary>
    [Fact]
    public async Task ScreenSilence_TheScreenStopsReporting_StopsTheSongAfterTheLimit()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));
        var ended = 0;
        _service.PerformanceEnded += (_, _) => ended++;
        await RunSongAsync(TimeSpan.FromSeconds(30), screenReports: true);

        _clock.Advance(PlaybackService.SilentScreenLimit - TimeSpan.FromSeconds(0.5));
        await _service.TickAsync();
        await ConclusionsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        AssertNotStoppedForSilence(performance);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await _service.TickAsync();
        await ConclusionsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
        Assert.Equal(1, ended);
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _breakMusic.Received().RestoreAsync(Arg.Any<CancellationToken>());
        _flash.Received(1).Show("Lost the screen, so the song was stopped.", FlashType.Warning);
        Assert.True(_logger.HasEntry(LogLevel.Warning, "no playback report"));

        // Never brought back: a screen reporting again later finds nothing to resume.
        RaiseScreenReport(position: TimeSpan.FromSeconds(40));
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true);
        Assert.Null(_service.CurrentPerformance);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    /// <summary>A paused song has nothing for the screen to report; neither the pause nor the first
    /// seconds after Play again count as silence.</summary>
    [Fact]
    public async Task ScreenSilence_APause_DoesNotStopTheSong()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true);

        await _service.PauseAsync();
        await RunSongAsync(TimeSpan.FromMinutes(2), screenReports: false);
        Assert.Equal(PlaybackState.Paused, _service.State);

        await _service.PlayAsync();
        await RunSongAsync(PlaybackService.SilentScreenLimit - TimeSpan.FromSeconds(2), screenReports: false);
        await RunSongAsync(TimeSpan.FromSeconds(30), screenReports: true);

        AssertNotStoppedForSilence(performance);
    }

    /// <summary>A page that reloads (a crash brought back) is quiet for a few seconds; reporting again
    /// inside the limit keeps the song.</summary>
    [Fact]
    public async Task ScreenSilence_TheScreenReportsAgainBeforeTheLimit_KeepsTheSong()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true);

        for (var gap = 0; gap < 3; gap++)
        {
            await RunSongAsync(PlaybackService.SilentScreenLimit - TimeSpan.FromSeconds(2), screenReports: false);
            await RunSongAsync(TimeSpan.FromSeconds(2), screenReports: true);
        }

        AssertNotStoppedForSilence(performance);
    }

    /// <summary>The screen holding the song before its first words reports the hold every second:
    /// that is the page alive, not silence.</summary>
    [Fact]
    public async Task ScreenSilence_ALongLeadInHold_DoesNotStopTheSong()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));

        for (var second = 0; second < 20; second++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            RaiseScreenReport(isHolding: true);
            await _service.TickAsync();
        }
        await ConclusionsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        AssertNotStoppedForSilence(performance);
    }

    /// <summary>A page that dies while holding the lead-in goes quiet like any other, and the song stops.</summary>
    [Fact]
    public async Task ScreenSilence_TheScreenGoesQuietDuringTheLeadInHold_StopsTheSong()
    {
        await PlayingAsync(TimeSpan.FromHours(1));
        for (var second = 0; second < 3; second++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            RaiseScreenReport(isHolding: true);
            await _service.TickAsync();
        }

        await RunSongAsync(PlaybackService.SilentScreenLimit + TimeSpan.FromSeconds(1), screenReports: false);

        Assert.Equal(PlaybackState.Stopped, _service.State);
        _flash.Received(1).Show("Lost the screen, so the song was stopped.", FlashType.Warning);
    }

    /// <summary>Ticks landing before the stop has run (it runs off the tick) stop the song once and
    /// tell the host once.</summary>
    [Fact]
    public async Task ScreenSilence_TicksBeforeTheStopRuns_StopTheSongOnce()
    {
        await PlayingAsync(TimeSpan.FromHours(1));
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true);
        var held = new List<Func<Task>>();
        _service.DeferConclusion = work => { lock (held) held.Add(work); };

        for (var tick = 0; tick < 4; tick++)
        {
            _clock.Advance(PlaybackService.SilentScreenLimit);
            await _service.TickAsync();
        }

        Func<Task>[] stops;
        lock (held) stops = [.. held];
        Assert.Single(stops);
        _flash.Received(1).Show("Lost the screen, so the song was stopped.", FlashType.Warning);
        await stops[0]().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    /// <summary>After Play the screen has the start wait's own limit to answer, not this one.</summary>
    [Fact]
    public async Task ScreenSilence_TheScreenSlowToAnswerPlay_IsLeftToTheStartWait()
    {
        var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15));
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true, service);

        await service.PauseAsync();
        await service.PlayAsync();
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: false, service);
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true, service);

        Assert.Equal(PlaybackState.Playing, service.State);
        Assert.Same(performance, service.CurrentPerformance);
        service.Dispose();
    }

    /// <summary>Each song is watched only once its own screen has reported on it: what the last song's
    /// screen said carries nothing over.</summary>
    [Fact]
    public async Task ScreenSilence_TheNextSong_StartsUnwatched()
    {
        await PlayingAsync(TimeSpan.FromHours(1));
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true);
        await _service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var (next, nextMedia) = CreateNextPerformance();
        nextMedia.Duration = TimeSpan.FromHours(1);
        await _service.LoadAsync(next, nextMedia).WaitAsync(TimeSpan.FromSeconds(5));
        await _service.PlayAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await RunSongAsync(TimeSpan.FromSeconds(30), screenReports: false);

        AssertNotStoppedForSilence(next);
    }

    /// <summary>A song moved from the screen to a receiver mid-song is no longer watched, though the
    /// screen had been reporting on it.</summary>
    [Fact]
    public async Task ScreenSilence_TheSongMovesToAReceiver_IsNoLongerWatched()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));
        await RunSongAsync(TimeSpan.FromSeconds(10), screenReports: true);

        _display.ConnectedDeviceId.Returns("Living Room TV");
        ConnectScreens(0);
        await RunSongAsync(TimeSpan.FromSeconds(30), screenReports: false);

        AssertNotStoppedForSilence(performance);
    }

    /// <summary>A receiver reports only when its player changes, never every second, so it is not
    /// watched: a song on it plays on through a long quiet stretch.</summary>
    [Fact]
    public async Task ScreenSilence_AReceiverThatGoesQuiet_IsNotWatched()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        var (performance, _) = await PlayingAsync(TimeSpan.FromHours(1));

        _display.PlaybackStatusChanged += Raise.Event<EventHandler<DisplayPlaybackStatus>>(_display,
            new DisplayPlaybackStatus { Position = TimeSpan.FromSeconds(1), IsPlaying = true, SampledAtUtc = Now });
        await RunSongAsync(TimeSpan.FromSeconds(30), screenReports: false);

        AssertNotStoppedForSilence(performance);
    }

    /// <summary>An ad is nobody's song: one whose screen goes quiet runs out on the clock as before.</summary>
    [Fact]
    public async Task ScreenSilence_AnAdOnAQuietScreen_IsNotStopped()
    {
        await _service.PlayAdAsync(new AdPlayback { Visual = CreateAd(TimeSpan.FromMinutes(1)), Duration = TimeSpan.FromMinutes(1) });
        RaiseScreenReport(position: TimeSpan.FromSeconds(1));

        await RunSongAsync(TimeSpan.FromSeconds(20), screenReports: false);

        Assert.True(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Playing, _service.State);
        _flash.DidNotReceive().Show(Arg.Is<string>(s => s.Contains("Lost the screen")), Arg.Any<FlashType>());
    }

    // --- the display's own end, and a lead-in hold ---

    /// <summary>A song the screen says it finished, reported well after the play that started it.</summary>
    private void RaiseScreenEnded(TimeSpan? sampledAfterNow = null, string? streamUrl = null)
        => RaiseScreenReport(hasEnded: true, sampledAtUtc: Now + (sampledAfterNow ?? TimeSpan.FromSeconds(2)), streamUrl: streamUrl);

    private void RaiseScreenReport(
        bool hasEnded = false, bool isHolding = false, TimeSpan? position = null, DateTime? sampledAtUtc = null, string? streamUrl = null)
        => _screenServer.StateReceived += Raise.EventWith(_screenServer, new ScreenStateReceivedEventArgs
        {
            ScreenId = "Screen 1",
            State = new ScreenPlaybackState
            {
                // What the screen was last loaded with, unless a test says otherwise.
                StreamUrl = streamUrl ?? LastBroadcast<LoadMediaCommand>()?.StreamUrl ?? string.Empty,
                IsPlaying = !hasEnded,
                Position = position ?? TimeSpan.Zero,
                SampledAtUtc = sampledAtUtc ?? Now,
                HasEnded = hasEnded,
                IsHolding = isHolding,
            },
        });

    private async Task<(Performance Performance, Media Media)> PlayingAsync(TimeSpan? duration = null)
    {
        var (performance, media) = CreatePerformance();
        media.Duration = duration ?? TimeSpan.FromHours(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        return (performance, media);
    }

    /// <summary>A stream that stops short of the media's duration never runs the clock out, so the
    /// display's own end concludes the song.</summary>
    [Fact]
    public async Task SongEnded_WhilePlaying_ConcludesTheSong()
    {
        var (performance, _) = await PlayingAsync();

        RaiseScreenEnded();
        await ConclusionsAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _queueService.Received(1).RotateQueueAsync(performance.SingerId);
    }

    [Fact]
    public async Task SongEnded_ReportedTwice_ConcludesOnce()
    {
        var (performance, _) = await PlayingAsync();

        RaiseScreenEnded();
        RaiseScreenEnded();
        await ConclusionsAsync();

        Assert.Single(_logger.Entries.ToArray(), e => e.Message.StartsWith("Playback concluded", StringComparison.Ordinal));
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _queueService.Received(1).RotateQueueAsync(performance.SingerId);
    }

    /// <summary>The clock and the display's end arriving together retire the song once, never
    /// twice: a second dequeue and rotation would cost the next singer their turn.</summary>
    /// <remarks>The end is accepted while the song still plays, the clock then concludes it and parks
    /// inside its stream close, and only then does the end's deferred conclusion run. Past the
    /// guard it concludes the song a second time: the dequeue happens once only because the first
    /// conclusion has not yet read the song, so the conclusion itself is what is counted.</remarks>
    [Fact]
    public async Task SongEnded_RacingTheClock_ConcludesOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaStreams.CloseAsync(Arg.Any<string>()).Returns(_ => gate.Task);
        Func<Task>? deferred = null;
        _service.DeferConclusion = work => deferred = work;

        var (performance, _) = await PlayingAsync(TimeSpan.FromMilliseconds(1));
        _clock.Advance(TimeSpan.FromMilliseconds(5));

        RaiseScreenEnded();
        var tick = _service.TickAsync();
        Assert.NotNull(deferred);
        var late = deferred();

        gate.SetResult();
        await Task.WhenAll(tick, late);

        Assert.Single(_logger.Entries.ToArray(), e => e.Message.StartsWith("Playback concluded", StringComparison.Ordinal));
        _queueService.Received(1).UnlockTopSlot();
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _queueService.Received(1).RotateQueueAsync(performance.SingerId);
    }

    /// <summary>Holds a conclusion inside its display stop, where the song is claimed but still
    /// reads as playing, and returns the release.</summary>
    private TaskCompletionSource ParkConclusionsInTheStop()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _screenServer.BroadcastCommandAsync(Arg.Any<StopCommand>()).Returns(_ => stopped.Task);
        return stopped;
    }

    /// <summary>A screen keeps reporting its end, so one can land while the first is still taking
    /// the song down: the same end, not a second song to retire.</summary>
    [Fact]
    public async Task SongEnded_AgainWhileConcluding_ConcludesOnce()
    {
        var (performance, _) = await PlayingAsync();
        var stopped = ParkConclusionsInTheStop();
        List<Func<Task>> deferred = [];
        _service.DeferConclusion = deferred.Add;

        RaiseScreenEnded();
        var first = deferred[0]();

        RaiseScreenEnded();
        Assert.Equal(2, deferred.Count);
        var second = deferred[1]();

        stopped.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(_logger.Entries.ToArray(), e => e.Message.StartsWith("Playback concluded", StringComparison.Ordinal));
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _queueService.Received(1).RotateQueueAsync(performance.SingerId);
    }

    /// <summary>A conclusion leaves nothing claimed behind it: the next song still concludes.</summary>
    [Fact]
    public async Task SongEnded_OnTheNextSong_ConcludesThatSongToo()
    {
        await PlayingAsync();
        RaiseScreenEnded();
        await ConclusionsAsync();

        var (next, _) = await PlayingAsync();
        RaiseScreenEnded();
        await ConclusionsAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        await _performanceService.Received(1).DequeueAsync(next.SingerId, next.Id);
    }

    /// <summary>The clock running out while the display's end is still taking the song down
    /// retires it once.</summary>
    [Fact]
    public async Task ClockRunsOut_WhileTheDisplaysEndConcludes_ConcludesOnce()
    {
        var (performance, _) = await PlayingAsync(TimeSpan.FromMilliseconds(1));
        var stopped = ParkConclusionsInTheStop();
        Func<Task>? deferred = null;
        _service.DeferConclusion = work => deferred = work;

        RaiseScreenEnded();
        Assert.NotNull(deferred);
        var ending = deferred();

        _clock.Advance(TimeSpan.FromMilliseconds(5));
        var tick = _service.TickAsync();

        stopped.SetResult();
        await Task.WhenAll(ending, tick);

        Assert.Single(_logger.Entries.ToArray(), e => e.Message.StartsWith("Playback concluded", StringComparison.Ordinal));
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _queueService.Received(1).RotateQueueAsync(performance.SingerId);
    }

    /// <summary>After a rebuild the old stream can still play out; its end is not this song's.</summary>
    [Fact]
    public async Task SongEnded_ForAStreamNoLongerLoaded_IsIgnored()
    {
        await PlayingAsync();

        RaiseScreenEnded(streamUrl: "http://host/media/an-old-stream/stream.m3u8");

        Assert.Equal(0, ConclusionsDeferred());
        Assert.Equal(PlaybackState.Playing, _service.State);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    /// <summary>An end sampled before the host's last seek belongs to where the song was.</summary>
    /// <remarks>The seek lands well after the play, so it is the seek alone that rules the end out.</remarks>
    [Fact]
    public async Task SongEnded_SampledBeforeTheLastSeek_IsIgnored()
    {
        await PlayingAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(1300));
        await _service.SeekAsync(TimeSpan.FromSeconds(30));

        RaiseScreenEnded(sampledAfterNow: TimeSpan.FromMilliseconds(-100));

        Assert.Equal(0, ConclusionsDeferred());
        Assert.Equal(PlaybackState.Playing, _service.State);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    /// <summary>Nor can the display have played out a song in the moment since the seek landed.</summary>
    [Fact]
    public async Task SongEnded_JustAfterASeek_IsIgnored()
    {
        await PlayingAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(1300));
        await _service.SeekAsync(TimeSpan.FromSeconds(30));

        RaiseScreenEnded(sampledAfterNow: TimeSpan.FromMilliseconds(300));

        Assert.Equal(0, ConclusionsDeferred());
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task SongEnded_WhilePaused_IsIgnored()
    {
        var (performance, _) = await PlayingAsync();
        await _service.PauseAsync();

        RaiseScreenEnded();

        Assert.Equal(0, ConclusionsDeferred());
        Assert.Equal(PlaybackState.Paused, _service.State);
        Assert.Same(performance, _service.CurrentPerformance);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task SongEnded_WhileTheScreenIsHolding_IsIgnored()
    {
        await PlayingAsync();
        RaiseScreenReport(isHolding: true);

        RaiseScreenEnded();

        Assert.Equal(0, ConclusionsDeferred());
        Assert.Equal(PlaybackState.Playing, _service.State);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    /// <summary>The screen holds the song at its zero before a singer's first words; the console's
    /// clock holds there with it rather than running on and jumping back.</summary>
    [Fact]
    public async Task Holding_KeepsTheClockAtTheSongsStart()
    {
        await PlayingAsync();

        // The clock ran on from the play before the screen said it was holding.
        _clock.Advance(TimeSpan.FromMilliseconds(30));
        await _service.TickAsync();
        Assert.Equal(TimeSpan.FromMilliseconds(30), _service.Position);

        RaiseScreenReport(isHolding: true, sampledAtUtc: Now.AddMilliseconds(-400));
        _clock.Advance(TimeSpan.FromMilliseconds(30));
        await _service.TickAsync();
        await _service.TickAsync();

        Assert.Equal(TimeSpan.Zero, _service.Position);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task AfterTheHold_TheClockRunsOnFromTheStart()
    {
        var time = new FakeTimeProvider();
        using var service = MakeService(TimeSpan.Zero, time: time);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        RaiseScreenReport(isHolding: true, sampledAtUtc: time.GetUtcNow().UtcDateTime);
        time.Advance(TimeSpan.FromMilliseconds(30));
        await service.TickAsync();

        RaiseScreenReport(position: TimeSpan.Zero, sampledAtUtc: time.GetUtcNow().UtcDateTime);
        time.Advance(TimeSpan.FromMilliseconds(30));
        await service.TickAsync();

        Assert.Equal(TimeSpan.FromMilliseconds(30), service.Position);
    }

    /// <summary>A hold reported while the host has the song paused does not move anything.</summary>
    [Fact]
    public async Task Holding_WhilePaused_LeavesThePlayheadAlone()
    {
        await PlayingAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(30));
        await _service.PauseAsync();

        RaiseScreenReport(isHolding: true);

        Assert.Equal(TimeSpan.FromSeconds(30), _service.Position);
    }

    /// <summary>A seek drops the rest of the screen's hold, so the clock runs from the seek.</summary>
    [Fact]
    public async Task Holding_ThenASeek_RunsTheClockAgain()
    {
        await PlayingAsync();
        RaiseScreenReport(isHolding: true);

        await _service.SeekAsync(TimeSpan.FromSeconds(30));
        _clock.Advance(TimeSpan.FromMilliseconds(30));
        await _service.TickAsync();

        Assert.Equal(TimeSpan.FromSeconds(30) + TimeSpan.FromMilliseconds(30), _service.Position);
    }

    /// <summary>Timer.Dispose does not wait out a callback already running, so a tick can arrive
    /// after the pause stopped the clock. Calling it directly is that late callback.</summary>
    [Fact]
    public async Task TickAsync_ArrivingAfterAPause_DoesNotRunTheSongToItsEnd()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.PauseAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        await _service.TickAsync();

        Assert.Equal(TimeSpan.Zero, _service.Position);
        Assert.Equal(PlaybackState.Paused, _service.State);
        Assert.Same(performance, _service.CurrentPerformance);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    [Fact]
    public async Task TickAsync_DoesNotEnd_WhenDurationNotExceeded()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromHours(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        await _service.TickAsync();

        Assert.Equal(TimeSpan.FromMilliseconds(10), _service.Position);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task TickAsync_StopsPlayback_WhenPositionExceedsDuration()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // The clock's own timer, not a hand-called tick, is what runs the song out.
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        await WaitForAsync(() => _service.State == PlaybackState.Stopped);

        Assert.Equal(PlaybackState.Stopped, _service.State);
        await _performanceService.Received().DequeueAsync(performance.SingerId, performance.Id);
    }

    [Fact]
    public async Task SeekAsync_MovesThePlayheadAndTellsTheScreens()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        await _service.LoadAsync(performance, media);

        await _service.SeekAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(TimeSpan.FromMinutes(1), _service.Position);
        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<SeekCommand>());
    }

    // A click at the very end of a progress bar lands on or past the last pixel.
    [Fact]
    public async Task SeekAsync_PastTheEnd_StopsAtTheEnd()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        await _service.LoadAsync(performance, media);

        await _service.SeekAsync(TimeSpan.FromMinutes(9));

        Assert.Equal(TimeSpan.FromMinutes(4), _service.Position);
    }

    [Fact]
    public async Task SeekAsync_BeforeTheStart_StopsAtZero()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        await _service.LoadAsync(performance, media);

        await _service.SeekAsync(TimeSpan.FromSeconds(-30));

        Assert.Equal(TimeSpan.Zero, _service.Position);
    }

    /// <summary>A song of unknown length still seeks; there is just nothing to clamp against.</summary>
    [Fact]
    public async Task SeekAsync_WithNoDuration_MovesAnyway()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = null;
        await _service.LoadAsync(performance, media);

        await _service.SeekAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(TimeSpan.FromMinutes(2), _service.Position);
    }

    [Fact]
    public async Task SeekAsync_WithNothingLoaded_DoesNothing()
    {
        await _service.SeekAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(TimeSpan.Zero, _service.Position);
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<SeekCommand>());
    }

    [Fact]
    public async Task TickAsync_RaisesPositionChangedOnly_WhileTheSongIsStillPlaying()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        var positions = 0;
        var states = 0;
        _service.PositionChanged += (_, _) => positions++;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => states++);

        await _service.TickAsync();

        Assert.Equal(1, positions);
        Assert.Equal(0, states);
    }

    [Fact]
    public async Task TickAsync_AnnouncesPlaybackChanged_WhenTheSongRunsOut()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromSeconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // Past the end, so the tick concludes the performance rather than interpolating. Seek
        // publishes PlaybackChanged of its own, so the counter starts after it.
        await _service.SeekAsync(TimeSpan.FromSeconds(1));

        var states = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => states++);

        await _service.TickAsync();

        Assert.Equal(1, states);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    [Fact]
    public async Task ScreenReconnect_LeavesThePositionClockRunning()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // Off zero, so the reconnect sync sends the seek this waits on.
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await _service.TickAsync();
        _screenServer.ClearReceivedCalls();

        // The reconnect sync stops the clock to reload the screen; the song is still playing, so
        // it has to be running again by the time that finishes or the playhead sticks.
        RaiseScreenConnected();
        Assert.True(await WaitForBroadcastAsync<SeekCommand>());

        var ticks = 0;
        _service.PositionChanged += (_, _) => Interlocked.Increment(ref ticks);

        // The sync restarts the clock after its seek goes out, so a tick is fired until one lands.
        for (var i = 0; i < 200 && Volatile.Read(ref ticks) == 0; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(10);
        }

        Assert.True(ticks > 0, "the clock never ticked again after the screen reconnected");
    }

    [Fact]
    public async Task PositionClock_GoesSilentOnStop_EvenWhenSeeksRacedEachOther()
    {
        var clock = new TimerCountingClock();
        using var service = MakeService(TimeSpan.Zero, time: clock);
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        // Seek stops and restarts the clock, so concurrent seeks race that swap: unsynchronised,
        // one assigns a Timer the other has already replaced, orphaned and never disposed.
        await Task.WhenAll(Enumerable.Range(0, 64).Select(i =>
            Task.Run(() => service.SeekAsync(TimeSpan.FromSeconds(i % 5)))));

        await service.StopAsync();

        // Counted rather than listened for: an orphan's tick finds no current timer and returns
        // without a PositionChanged, so silence alone would pass with one still running.
        Assert.Equal(0, clock.LiveTimers);
    }

    /// <summary>A fake clock that knows how many of its timers are still undisposed.</summary>
    private sealed class TimerCountingClock : FakeTimeProvider
    {
        private int _live;

        public int LiveTimers => Volatile.Read(ref _live);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _live);
            return new CountedTimer(base.CreateTimer(callback, state, dueTime, period), this);
        }

        private sealed class CountedTimer(ITimer inner, TimerCountingClock clock) : ITimer
        {
            private int _disposed;

            public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    Interlocked.Decrement(ref clock._live);
                inner.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    // The bed yields to the song and comes back after it. Both live here because
    // PlaybackService is what knows a performance started and what knows one finished.
    [Fact]
    public async Task LoadAsync_SuspendsBreakMusic()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        await _breakMusic.Received(1).SuspendAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAsync_RefusedMedia_LeavesBreakMusicAlone()
    {
        var (performance, media) = CreatePerformance();
        media.Status = MediaStatus.Broken;

        await _service.LoadAsync(performance, media);

        await _breakMusic.DidNotReceive().SuspendAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAsync_DoesNotRestoreBreakMusic()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlaybackEnding_RestoresBreakMusic()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>A break music provider that throws on its stop (another app not answering) must not
    /// hold the song back: the real break music service over such a provider.</summary>
    [Fact]
    public async Task LoadAsync_BreakMusicWillNotStop_TheSongStillLoads()
    {
        var bed = Substitute.For<IBreakMusicProvider>();
        bed.SourceName.Returns("Jukebox");
        bed.StartAsync(Arg.Any<CancellationToken>()).Returns(true);
        bed.StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("app not answering")));
        using var breakMusic = new KHost.Domain.Services.BreakMusic.BreakMusicService(
            NullLogger<KHost.Domain.Services.BreakMusic.BreakMusicService>.Instance, [bed],
            Monitor(new KHost.Domain.Services.BreakMusic.BreakMusicService.ServiceOptions()), _broker, _venuesService, _flash);
        await breakMusic.InitializeAsync();
        await breakMusic.StartAsync();
        using var service = MakeService(TimeSpan.Zero, breakMusic: breakMusic);
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);

        Assert.Same(performance, service.CurrentPerformance);
        Assert.Equal(BreakMusicState.Stopped, breakMusic.State);
    }

    // --- a step of a song's end that fails: the rest still runs ---

    private static Task Fails() => Task.FromException(new InvalidOperationException("database is locked"));

    /// <summary>A transient database error on the dequeue skipped the rotation, the gap and the bed,
    /// leaving the room silent.</summary>
    [Fact]
    public async Task PlaybackEnding_TheDequeueFails_StillRotatesAndBringsTheBedBack()
    {
        _performanceService.DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>()).Returns(_ => Fails());

        await EndAPerformanceAsync();

        await _queueService.Received(1).RotateQueueAsync(Arg.Any<Guid>());
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
        Assert.Null(_service.CurrentPerformance);
    }

    [Fact]
    public async Task PlaybackEnding_TheRotationFails_StillOffersTheGapAndBringsTheBedBack()
    {
        _queueService.RotateQueueAsync(Arg.Any<Guid>()).Returns(_ => Fails());
        var ended = 0;
        _service.PerformanceEnded += (_, _) => ended++;

        await EndAPerformanceAsync();

        Assert.Equal(1, ended);
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlaybackEnding_AGapHandlerThrows_StillBringsTheBedBack()
    {
        _service.PerformanceEnded += (_, _) => throw new InvalidOperationException("ad playlist unreadable");

        await EndAPerformanceAsync();

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlaybackEnding_TheGapsFillFails_StillBringsTheBedBack()
    {
        _service.PerformanceEnded += (_, gap) => gap.Fill(Fails());

        await EndAPerformanceAsync();

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>The song is over whatever the bed does: the end still finishes and says so.</summary>
    [Fact]
    public async Task PlaybackEnding_TheBedWillNotComeBack_TheSongStillEnds()
    {
        _breakMusic.RestoreAsync(Arg.Any<CancellationToken>()).Returns(_ => Fails());

        await EndAPerformanceAsync();

        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentPerformance);
    }

    [Fact]
    public async Task AdEnding_TheBedWillNotComeBack_TheAdStillEnds()
    {
        _breakMusic.RestoreAsync(Arg.Any<CancellationToken>()).Returns(_ => Fails());
        await _service.PlayAdAsync(CreateAd(TimeSpan.FromMilliseconds(1)));

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    /// <summary>A silent still leaves the bed alone, but the ended song already put it down.</summary>
    [Fact]
    public async Task PlaybackEnding_ASilentAdTakesTheGap_BringsTheBedBackUnderIt()
    {
        _service.PerformanceEnded += (_, gap) => gap.Fill(_service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateStillAd(),
            Duration = TimeSpan.FromSeconds(10),
        }));

        await EndAPerformanceAsync();

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>The other half of the rule: nothing plays underneath an ad the room can hear.</summary>
    [Fact]
    public async Task PlaybackEnding_AnAdWithItsOwnAudioTakesTheGap_LeavesTheBedDown()
    {
        _service.PerformanceEnded += (_, gap) => gap.Fill(_service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateAd(),
            Duration = TimeSpan.FromSeconds(10),
        }));

        await EndAPerformanceAsync();

        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>A second start (a click again while the bed fades, a held Ctrl+Enter) lands while the
    /// first is still loading. Whatever order they finish in, the screen's last load must be followed
    /// by a play: a load after the last play leaves the screen holding a stopped song while the
    /// console runs its playhead as if it were playing.</summary>
    [Fact]
    public async Task TwoStartsWhileTheBedFades_TheScreenIsToldToPlayAfterItsLastLoad()
    {
        var (performance, media) = DriveAReceiver();

        // The bed takes its time going down for the second start, as it does when that start
        // queues behind the first one's fade.
        var firstBedDown = new TaskCompletionSource();
        var secondBedDown = new TaskCompletionSource();
        _breakMusic.SuspendAsync(Arg.Any<CancellationToken>()).Returns(_ => firstBedDown.Task, _ => secondBedDown.Task);

        var first = LoadAndPlayAsync(performance, media);
        var second = LoadAndPlayAsync(performance, media);
        firstBedDown.SetResult();

        // Not awaited before the second is let go: Load and Play take turns, so the first start's
        // play may be queued behind the second load, and awaiting it here would never finish.
        await Task.Delay(100);
        secondBedDown.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Equal([nameof(IDisplayProvider.LoadAsync), nameof(IDisplayProvider.PlayAsync)], TransportSent().TakeLast(2));
    }

    /// <summary>The same two starts with the bed down for both at once: the loads go out first and
    /// a play still follows the last of them.</summary>
    [Fact]
    public async Task TwoStartsReleasedTogether_TheScreenIsToldToPlayAfterItsLastLoad()
    {
        var (performance, media) = DriveAReceiver();
        var bedDown = new TaskCompletionSource();
        _breakMusic.SuspendAsync(Arg.Any<CancellationToken>()).Returns(_ => bedDown.Task);

        var first = LoadAndPlayAsync(performance, media);
        var second = LoadAndPlayAsync(performance, media);
        bedDown.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Equal(nameof(IDisplayProvider.PlayAsync), TransportSent()[^1]);
    }

    /// <summary>A start landing after the first song is already playing reloads it, and the reload
    /// is played too: the console never reads Playing over a screen holding a stopped load.</summary>
    [Fact]
    public async Task AStartAfterTheFirstIsPlaying_IsPlayedAfterItsLoad()
    {
        var (performance, media) = DriveAReceiver();

        await LoadAndPlayAsync(performance, media);
        await LoadAndPlayAsync(performance, media);

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Equal(
            [nameof(IDisplayProvider.LoadAsync), nameof(IDisplayProvider.PlayAsync), nameof(IDisplayProvider.LoadAsync), nameof(IDisplayProvider.PlayAsync)],
            TransportSent());
    }

    /// <summary>The host's Play pressed while a song is still loading waits for that load: the screen
    /// gets the song before it is told to play it, never a play for nothing followed by a load.</summary>
    [Fact]
    public async Task PlayPressedWhileTheSongLoads_GoesOutAfterTheLoad()
    {
        var (performance, media) = DriveAReceiver();
        var bedDown = new TaskCompletionSource();
        _breakMusic.SuspendAsync(Arg.Any<CancellationToken>()).Returns(_ => bedDown.Task);

        var load = _service.LoadAsync(performance, media);
        var play = _service.PlayAsync();
        bedDown.SetResult();
        await Task.WhenAll(load, play);

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Equal([nameof(IDisplayProvider.LoadAsync), nameof(IDisplayProvider.PlayAsync)], TransportSent());
    }

    private (Performance Performance, Media Media) DriveAReceiver()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        return CreatePerformance();
    }

    private async Task LoadAndPlayAsync(Performance performance, Media media)
    {
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
    }

    /// <summary>The loads and plays sent to the display, in the order they went.</summary>
    private List<string> TransportSent() => _display.ReceivedCalls()
        .Select(c => c.GetMethodInfo().Name)
        .Where(n => n is nameof(IDisplayProvider.LoadAsync) or nameof(IDisplayProvider.PlayAsync))
        .ToList();

    // Rotation is what the next singer is waiting on, so the bed must not come back ahead of it.
    [Fact]
    public async Task PlaybackEnding_RestoresBreakMusicAfterRotating()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Received.InOrder(() =>
        {
            _queueService.RotateQueueAsync(performance.SingerId);
            _breakMusic.RestoreAsync(Arg.Any<CancellationToken>());
        });
    }

    /// <summary>The host starts the next song while the last one is still being wrapped up (its
    /// dequeue, rotation and gap all await). The new song's suspend finds the bed already down, so
    /// the ended song's restore would bring it back under the new one.</summary>
    [Fact]
    public async Task PlaybackEnding_TheNextSongLoadedBeforeTheBedComesBack_LeavesTheBedDown()
    {
        var (first, firstMedia) = CreatePerformance();
        firstMedia.Duration = TimeSpan.FromMilliseconds(1);
        await _service.LoadAsync(first, firstMedia);
        await _service.PlayAsync();
        _breakMusic.ClearReceivedCalls();

        var rotating = new TaskCompletionSource();
        var rotationStarted = new TaskCompletionSource();
        _queueService.RotateQueueAsync(first.SingerId).Returns(_ =>
        {
            rotationStarted.TrySetResult();
            return rotating.Task;
        });

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        var ending = _service.TickAsync();
        await rotationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var (next, nextMedia) = CreatePerformance();
        await _service.LoadAsync(next, nextMedia);
        rotating.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(next, _service.CurrentPerformance);
        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
    }

    private static Media CreateAd(TimeSpan? duration = null) => new()
    {
        Id = Guid.NewGuid(),
        FilePath = "/media/spot.mp4",
        Title = "Happy Hour",
        Status = MediaStatus.Ready,
        Type = MediaType.Video,
        Duration = duration ?? TimeSpan.FromSeconds(20),
    };

    [Fact]
    public async Task PlayAdAsync_PlaysOnTheMainChannel()
    {
        Assert.True(await _service.PlayAdAsync(CreateAd()));

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.True(_service.IsPlayingAd);
        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
    }

    // An ad is nobody's turn, so none of the queue machinery a performance triggers may run.
    [Fact]
    public async Task PlayAdAsync_DoesNotTouchTheSingerQueue()
    {
        await _service.PlayAdAsync(CreateAd());

        await _queueService.DidNotReceive().MoveUserToStartAsync(Arg.Any<Guid>());
        _queueService.DidNotReceive().LockTopSlot();
    }

    [Fact]
    public async Task PlayAdAsync_LeavesCurrentPerformanceNull()
    {
        await _service.PlayAdAsync(CreateAd());

        Assert.Null(_service.CurrentPerformance);
        Assert.Null(_service.CurrentlyPerformingUserId);
    }

    [Fact]
    public async Task PlayAdAsync_SuspendsBreakMusic()
    {
        await _service.PlayAdAsync(CreateAd());

        await _breakMusic.Received(1).SuspendAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAdAsync_RefusesMediaThatIsNotReady()
    {
        var ad = CreateAd();
        ad.Status = MediaStatus.Broken;

        Assert.False(await _service.PlayAdAsync(ad));
        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    // Nothing watches an ad the way a host watches a song, and the clock ends playback by
    // duration. One without a duration would hold the main channel all night.
    [Fact]
    public async Task PlayAdAsync_RefusesMediaWithNoDuration()
    {
        var ad = CreateAd();
        ad.Duration = null;

        Assert.False(await _service.PlayAdAsync(ad));
        Assert.False(_service.IsPlayingAd);
    }

    [Fact]
    public async Task PlayAdAsync_RefusesMediaWithZeroDuration()
    {
        Assert.False(await _service.PlayAdAsync(CreateAd(TimeSpan.Zero)));
    }

    [Fact]
    public async Task PlayAdAsync_WhileAPerformanceIsLoaded_IsRefused()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        Assert.False(await _service.PlayAdAsync(CreateAd()));

        Assert.Same(performance, _service.CurrentPerformance);
        Assert.False(_service.IsPlayingAd);
    }

    [Fact]
    public async Task PlayAdAsync_WithNoScreens_ClearsItselfRatherThanHoldingTheChannel()
    {
        ConnectScreens(0);

        Assert.False(await _service.PlayAdAsync(CreateAd()));

        Assert.False(_service.IsPlayingAd);
        Assert.Null(_service.CurrentMedia);
        // Otherwise the bed stays suspended behind an ad that never plays or ends.
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    // Nothing runs the clock for an ad that never loaded, so a failure left unwound holds the main
    // channel and the bed until the next button press.
    [Fact]
    public async Task PlayAdAsync_TheStreamWillNotOpen_TellsTheHost()
    {
        FailTheStreamOpen();

        var error = await Assert.ThrowsAsync<KHostException>(() => _service.PlayAdAsync(CreateAd()));

        Assert.Equal("KH-STREAM-OPEN", error.ReferenceCode);
    }

    [Fact]
    public async Task PlayAdAsync_TheStreamWillNotOpen_ClearsTheAd()
    {
        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.PlayAdAsync(CreateAd()));

        Assert.False(_service.IsPlayingAd);
        Assert.Null(_service.CurrentMedia);
        Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);
    }

    [Fact]
    public async Task PlayAdAsync_TheStreamWillNotOpen_BringsBreakMusicBack()
    {
        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.PlayAdAsync(CreateAd()));

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    // The ad this one replaced is still on the screen, and the venue card cannot come back over it.
    [Fact]
    public async Task PlayAdAsync_OverARunningAd_TheStreamWillNotOpen_StopsTheDisplay()
    {
        await _service.PlayAdAsync(CreateAd());
        _screenServer.ClearReceivedCalls();

        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.PlayAdAsync(CreateAd()));

        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<StopCommand>());
    }

    [Fact]
    public async Task PlayAdAsync_TheStreamWillNotOpen_RedrawsTheConsole()
    {
        FailTheStreamOpen();

        var raised = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => raised++);

        await Assert.ThrowsAsync<KHostException>(() => _service.PlayAdAsync(CreateAd()));

        Assert.True(raised > 0, "the console was never told the ad was abandoned");
    }

    [Fact]
    public async Task AnAdEnding_DoesNotDequeueOrRotate()
    {
        await _service.PlayAdAsync(CreateAd(TimeSpan.FromMilliseconds(1)));
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        // Ended, or the two assertions below would hold of an ad that never finished.
        Assert.False(_service.IsPlayingAd);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task AnAdEnding_RestoresBreakMusic()
    {
        await _service.PlayAdAsync(CreateAd(TimeSpan.FromMilliseconds(1)));
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnAdEnding_ClearsTheAdFlag()
    {
        await _service.PlayAdAsync(CreateAd(TimeSpan.FromMilliseconds(1)));
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Null(_service.CurrentMedia);
    }

    [Fact]
    public async Task StoppingAnAd_DoesNotRotateTheQueue()
    {
        await _service.PlayAdAsync(CreateAd());

        await _service.StopAsync();

        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());
        Assert.False(_service.IsPlayingAd);
    }

    // Loading over a running ad is the path that matters: stopping the ad first clears the flag on
    // its own, so a test that stops first passes even when Load never clears it.
    [Fact]
    public async Task LoadingAPerformanceOverARunningAd_ClearsTheAdFlag()
    {
        await _service.PlayAdAsync(CreateAd());
        Assert.True(_service.IsPlayingAd);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        Assert.False(_service.IsPlayingAd);
    }

    // The consequence of that flag surviving: the singer's own song would end down the ad path and
    // never dequeue them, leaving them stuck at the top of the queue.
    [Fact]
    public async Task APerformanceLoadedOverARunningAd_StillDequeuesWhenItEnds()
    {
        await _service.PlayAdAsync(CreateAd());

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        await _queueService.Received(1).RotateQueueAsync(performance.SingerId);
    }

    private static Media CreateStillAd(string format = "PNG") => new()
    {
        Id = Guid.NewGuid(),
        FilePath = "/media/card.png",
        Title = "Happy Hour Card",
        Status = MediaStatus.Ready,
        Type = MediaType.Video,
        Format = format,
        Duration = TimeSpan.FromSeconds(15),
    };

    private void VenueBranding(Guid? mediaId, string format = "PNG",
        ImageScaling? venueScaling = null, ImageScaling imageScaling = ImageScaling.Fit)
    {
        _venue!.Settings.BrandingImageMediaId = mediaId;
        _venue.Settings.BrandingImageScaling = venueScaling;

        if (mediaId is { } id)
        {
            _mediaService.ReadAsync(id).Returns(new Media
            {
                Id = id,
                FilePath = "/media/brand.png",
                Title = "Venue Card",
                Status = MediaStatus.Ready,
                ImageScaling = imageScaling,
                Format = format,
            });
        }

        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns(c => $"http://host/media/image/{c.ArgAt<Guid>(0)}");
    }

    [Fact]
    public async Task PlayAdAsync_AStill_ShowsItWithoutOpeningAEncode()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        Assert.True(await _service.PlayAdAsync(CreateStillAd()));

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>());
        await _mediaStreams.DidNotReceive().OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
    }

    // A still has no audio, so the room would sit in silence for its whole duration if the bed
    // yielded to it the way it yields to a video.
    [Fact]
    public async Task PlayAdAsync_AStill_LeavesBreakMusicPlaying()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        await _service.PlayAdAsync(CreateStillAd());

        await _breakMusic.DidNotReceive().SuspendAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAdAsync_AVideoAd_StillSuspendsBreakMusic()
    {
        await _service.PlayAdAsync(CreateAd());

        await _breakMusic.Received(1).SuspendAsync(Arg.Any<CancellationToken>());
    }

    // A voiceover loads into the background channel the library bed plays on (#24).
    [Fact]
    public async Task PlayAdAsync_AVoiceover_AsksTheBedToGiveUpTheBackgroundChannel()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) });

        await ((KHost.Domain.Services.BreakMusic.IYieldsTheBackgroundChannel)_breakMusic).Received(1).SuspendForBackgroundAudioAsync(Arg.Any<CancellationToken>());
        await _breakMusic.DidNotReceive().SuspendAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAdAsync_AVideoAd_LeavesTheBackgroundChannelToTheBed()
    {
        await _service.PlayAdAsync(CreateAd());

        await ((KHost.Domain.Services.BreakMusic.IYieldsTheBackgroundChannel)_breakMusic).DidNotReceive().SuspendForBackgroundAudioAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAdAsync_AStill_RunsOnTheHostClockAndEnds()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        var still = CreateStillAd();
        still.Duration = TimeSpan.FromMilliseconds(1);

        await _service.PlayAdAsync(still);
        Assert.Equal(PlaybackState.Playing, _service.State);

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    [Fact]
    public async Task PlayAdAsync_AStillWithNoScreens_IsRefused()
    {
        ConnectScreens(0);

        Assert.False(await _service.PlayAdAsync(CreateStillAd()));

        Assert.False(_service.IsPlayingAd);
        Assert.Null(_service.CurrentMedia);
    }

    /// <summary>Scaling belongs to a picture; the library's answer stands unless overridden.</summary>
    [Fact]
    public async Task TheCard_VenueSaidNothingAboutScaling_TakesTheImagesOwn()
    {
        VenueBranding(Guid.NewGuid(), venueScaling: null, imageScaling: ImageScaling.Original);

        _broker.Announce(new SelectedVenueChanged());

        bool Scaled() => _screenServer.ReceivedCalls().Any(call =>
            call.GetArguments().FirstOrDefault() is ShowImageCommand command
            && command.Scaling == ImageScaling.Original);

        await WaitForAsync(Scaled);

        Assert.True(Scaled(), "The image's own scaling never reached the screens.");
    }

    /// <summary>The same picture cards two rooms with different screen shapes; the venue wins.</summary>
    [Fact]
    public async Task TheCard_VenueChoseScaling_UsesItOverTheImagesOwn()
    {
        VenueBranding(Guid.NewGuid(), venueScaling: ImageScaling.Fill, imageScaling: ImageScaling.Original);

        _broker.Announce(new SelectedVenueChanged());

        bool Scaled() => _screenServer.ReceivedCalls().Any(call =>
            call.GetArguments().FirstOrDefault() is ShowImageCommand command
            && command.Scaling == ImageScaling.Fill);

        await WaitForAsync(Scaled);

        Assert.True(Scaled(), "The venue's scaling never reached the screens.");
    }

    /// <summary>An edit to the venue's card updates the screen now, not on the next transition.</summary>
    [Fact]
    public async Task VenueChanged_NothingPlaying_PutsTheNewCardUpAtOnce()
    {
        var brandingId = Guid.NewGuid();
        VenueBranding(brandingId);

        _broker.Announce(new SelectedVenueChanged());

        // The shared helper gives up quietly, so the assertion has to be made after it rather
        // than left to it.
        bool ShowsTheNewCard() => _screenServer.ReceivedCalls().Any(call =>
            call.GetArguments().FirstOrDefault() is ShowImageCommand command
            && command.Url.Contains(brandingId.ToString()));

        await WaitForAsync(ShowsTheNewCard);

        Assert.True(ShowsTheNewCard(), "The venue's new card never reached the screens.");
    }

    /// <summary>A still over a singer is worse than stale; raised once the song ends.</summary>
    [Fact]
    public async Task VenueChanged_WhileSomeoneIsSinging_LeavesTheirSongAlone()
    {
        VenueBranding(Guid.NewGuid());

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(3);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        _broker.Announce(new SelectedVenueChanged());
        await Task.Delay(60);

        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<ShowImageCommand>());
    }

    [Fact]
    public async Task PlaybackEnding_WithVenueBranding_ShowsTheCard()
    {
        var brandingId = Guid.NewGuid();
        VenueBranding(brandingId);

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>(c => c.Url.Contains(brandingId.ToString())));
    }

    [Fact]
    public async Task PlaybackEnding_WithNoVenueBranding_HidesWhateverWasThere()
    {
        VenueBranding(null);

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // Cleared because LoadAsync hides the card too: without this the assertion is satisfied by
        // that call and passes even when the end of a song leaves the last still on screen.
        _screenServer.ClearReceivedCalls();

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.True(await WaitForBroadcastAsync<HideImageCommand>());
    }

    // A branding row pointing at a song would otherwise be handed to the screen as an image URL
    // that serves nothing.
    [Fact]
    public async Task PlaybackEnding_WithBrandingThatIsNotAnImage_HidesInstead()
    {
        VenueBranding(Guid.NewGuid(), format: "MP4");

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.True(await WaitForBroadcastAsync<HideImageCommand>());
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<ShowImageCommand>());
    }

    [Fact]
    public void CurrentProgram_BeforeAnythingIsLoaded_IsIdle()
        => Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);

    [Fact]
    public async Task CurrentProgram_ASongLoaded_IsThatSongAndItsTurn()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        var playing = Assert.IsType<PlaybackProgram.Playing>(_service.CurrentProgram);
        Assert.Same(media, playing.Media);
        Assert.Same(performance, playing.Performance);
    }

    /// <summary>Nothing is performed, so the display must not be left believing a song is on.</summary>
    [Fact]
    public async Task CurrentProgram_ALoadThatFails_IsIdleAgain()
    {
        var (performance, media) = CreatePerformance();
        FailTheStreamOpen();

        await Assert.ThrowsAsync<KHostException>(() => _service.LoadAsync(performance, media));

        Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);
    }

    [Fact]
    public async Task CurrentProgram_ASongEnds_IsIdle()
    {
        await EndAPerformanceAsync();

        Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);
    }

    [Fact]
    public async Task CurrentProgram_AVideoAd_IsPlayingWithNobodysTurn()
    {
        var ad = CreateAd();

        await _service.PlayAdAsync(ad);

        var playing = Assert.IsType<PlaybackProgram.Playing>(_service.CurrentProgram);
        Assert.Same(ad, playing.Media);
        Assert.Null(playing.Performance);
    }

    /// <summary>The screen holds no library, so the program carries the picture's address and scaling.</summary>
    [Fact]
    public async Task CurrentProgram_AStillAd_CarriesItsImageAndScaling()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns(call => $"http://host/media/image/{call.Arg<Guid>()}");
        var still = CreateStillAd();
        still.ImageScaling = ImageScaling.Fill;

        await _service.PlayAdAsync(still);

        var shown = Assert.IsType<PlaybackProgram.AdStill>(_service.CurrentProgram);
        Assert.Equal($"http://host/media/image/{still.Id}", shown.ImageUrl);
        Assert.Equal(ImageScaling.Fill, shown.Scaling);
    }

    /// <summary>An audio-only spot has no picture of its own, so the venue's card stays up.</summary>
    [Fact]
    public async Task CurrentProgram_AnAudioOnlyAd_IsIdle()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) });

        Assert.True(_service.IsPlayingAd);
        Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);
    }

    [Fact]
    public async Task LoadAsync_HidesTheVenueCard()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<HideImageCommand>());
    }

    private async Task EndAPerformanceAsync()
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();
        _breakMusic.ClearReceivedCalls();

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();
    }

    [Fact]
    public async Task PlaybackEnding_RaisesPerformanceEnded()
    {
        var raised = 0;
        _service.PerformanceEnded += (_, _) => raised++;

        await EndAPerformanceAsync();

        Assert.Equal(1, raised);
    }

    // An ad is nobody's turn. Raising it here would count the ad towards the next ad, and could
    // chain them without a singer getting back on.
    [Fact]
    public async Task AnAdEnding_DoesNotRaisePerformanceEnded()
    {
        await _service.PlayAdAsync(CreateAd(TimeSpan.FromMilliseconds(1)));

        var raised = 0;
        _service.PerformanceEnded += (_, _) => raised++;

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(0, raised);
    }

    // The whole reason the gap carries work rather than being a plain void event: a handler that
    // starts an ad must finish starting it before the bed is brought back underneath it.
    [Fact]
    public async Task PlaybackEnding_AwaitsWorkRegisteredOnTheGap()
    {
        var finished = false;

        _service.PerformanceEnded += (_, gap) => gap.Fill(Task.Run(async () =>
        {
            await Task.Delay(30);
            finished = true;
        }));

        await EndAPerformanceAsync();

        Assert.True(finished);
    }

    [Fact]
    public async Task PlaybackEnding_WhenTheGapStartedAnAd_LeavesBreakMusicDown()
    {
        var ad = CreateAd();

        _service.PerformanceEnded += (_, gap) => gap.Fill(_service.PlayAdAsync(ad));

        await EndAPerformanceAsync();

        Assert.True(_service.IsPlayingAd);
        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlaybackEnding_WhenNothingTookTheGap_RestoresBreakMusic()
    {
        _service.PerformanceEnded += (_, _) => { };

        await EndAPerformanceAsync();

        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    private static Media CreateAudio(TimeSpan? duration = null) => new()
    {
        Id = Guid.NewGuid(),
        FilePath = "/media/voiceover.mp3",
        Title = "Voiceover",
        Status = MediaStatus.Ready,
        Type = MediaType.Video,
        Format = "MP3",
        Duration = duration ?? TimeSpan.FromSeconds(12),
    };

    // A still with a voiceover: the picture is on the main channel, the words on the bed's channel,
    // and the bed itself has to get out of the way because the room now hears the ad.
    [Fact]
    public async Task PlayAdAsync_AStillWithItsOwnAudio_UsesBothChannels()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        var ad = new AdPlayback
        {
            Visual = CreateStillAd(),
            Audio = CreateAudio(),
            Duration = TimeSpan.FromSeconds(12),
        };

        Assert.True(await _service.PlayAdAsync(ad));

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>());
        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<LoadBackgroundCommand>());
        await ((KHost.Domain.Services.BreakMusic.IYieldsTheBackgroundChannel)_breakMusic).Received(1).SuspendForBackgroundAudioAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAdAsync_AudioOnly_LeavesTheScreenAlone()
    {
        var ad = new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) };

        Assert.True(await _service.PlayAdAsync(ad));

        // Long enough for the screens provider to have heard the announce and drawn nothing.
        await Task.Delay(60);

        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<ShowImageCommand>());
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<LoadBackgroundCommand>());
    }

    // A voiceover-only ad loads nothing on the main channel, so CurrentMedia stays null and the
    // console read a bare "Ad playing"; the ad's own name comes from what it plays.
    [Fact]
    public async Task CurrentAd_AVoiceoverOnlyAd_IsNamedForItsSound()
    {
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) }));

        Assert.Null(_service.CurrentMedia);
        Assert.Equal("Voiceover", ((ICurrentAd)_service).Title);
    }

    [Fact]
    public async Task CurrentAd_AStillWithAVoiceover_IsNamedForItsPicture()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        Assert.True(await _service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateStillAd(),
            Audio = CreateAudio(),
            Duration = TimeSpan.FromSeconds(12),
        }));

        Assert.Equal("Happy Hour Card", ((ICurrentAd)_service).Title);
    }

    [Fact]
    public async Task CurrentAd_OnceTheAdEnds_HasNoName()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromMilliseconds(1) });

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Null(((ICurrentAd)_service).Title);
    }

    // The whole point of a segment: a clip out of a longer file costs no re-encode, because the
    // stream is simply opened at the offset.
    [Fact]
    public async Task PlayAdAsync_AnAudioSegment_OpensTheStreamAtTheOffset()
    {
        var ad = new AdPlayback
        {
            Audio = CreateAudio(TimeSpan.FromMinutes(5)),
            AudioStart = TimeSpan.FromSeconds(90),
            Duration = TimeSpan.FromSeconds(20),
        };

        await _service.PlayAdAsync(ad);

        await _mediaStreams.Received().OpenAsync("/media/voiceover.mp3", TimeSpan.FromSeconds(90),
            Arg.Any<int>(), 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAdAsync_RunsForTheCompositionsDurationNotTheFiles()
    {
        var ad = new AdPlayback
        {
            Audio = CreateAudio(TimeSpan.FromMinutes(5)),
            Duration = TimeSpan.FromMilliseconds(1),
        };

        await _service.PlayAdAsync(ad);
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
    }

    [Fact]
    public async Task AnAdWithItsOwnAudioEnding_HandsTheChannelBack()
    {
        var ad = new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromMilliseconds(1) };

        await _service.PlayAdAsync(ad);
        _screenServer.ClearReceivedCalls();

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        // Stopped before break music reclaims the channel, or the bed would come up over a
        // voiceover that is still playing on it.
        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<StopBackgroundCommand>());
        await _mediaStreams.Received().CloseAsync(Arg.Any<string>());
    }

    // The console's ad button stays live during an ad (no performance is loaded), so a second ad
    // replaces the first: the first one's voiceover must stop and its stream close, not run on.
    [Fact]
    public async Task PlayAdAsync_OverAnAdWithItsOwnAudio_ClosesTheFirstAdsAudio()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) });
        _screenServer.ClearReceivedCalls();

        Assert.True(await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) }));

        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<StopBackgroundCommand>());
        await _mediaStreams.Received().CloseAsync("stream-1");
        await _mediaStreams.DidNotReceive().CloseAsync("stream-2");
        Assert.True(_service.IsPlayingAd);
    }

    // The first ad's sound took the room from the bed. A silent still that replaces it has nothing to
    // hear, and a silent still runs over the bed: without this the room sat silent until it ended.
    [Fact]
    public async Task PlayAdAsync_ASilentStillOverAnAdWithSound_BringsTheBedBack()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) });
        var before = Restores();

        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(10) }));

        Assert.Equal(before + 1, Restores());
        Assert.True(_service.IsPlayingAd);
    }

    // Nothing was taken from the bed, or the new ad takes it again: no restore in between.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task PlayAdAsync_OverAnAd_OnlyASilentOneAfterSoundBringsTheBedBack(bool firstHasSound, bool secondHasSound)
    {
        AdPlayback Ad(bool sound) => sound
            ? new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) }
            : new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(10) };

        await _service.PlayAdAsync(Ad(firstHasSound));
        var before = Restores();

        Assert.True(await _service.PlayAdAsync(Ad(secondHasSound)));

        Assert.Equal(before, Restores());
    }

    // A host who needs the next singer up cannot be held by a fifteen-second card, so a load cuts
    // whatever ad is running rather than being refused behind it.
    [Fact]
    public async Task LoadAsync_WhileAnAdIsPlaying_CutsTheAdShort()
    {
        await _service.PlayAdAsync(CreateAd());
        Assert.True(_service.IsPlayingAd);

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        Assert.False(_service.IsPlayingAd);
        Assert.Same(performance, _service.CurrentPerformance);
        Assert.Same(media, _service.CurrentMedia);
    }

    // The main channel is reloaded with the song either way; the ad's own audio is on the other
    // channel, and only this hands it back. Otherwise a voiceover plays under the singer.
    [Fact]
    public async Task LoadAsync_WhileAnAdWithItsOwnAudioIsPlaying_HandsTheChannelBack()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) });
        _screenServer.ClearReceivedCalls();
        _mediaStreams.ClearReceivedCalls();

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<StopBackgroundCommand>());
        await _mediaStreams.Received().CloseAsync(Arg.Any<string>());
    }

    // Cutting an ad is not the same as one ending: what follows here is a song, so the bed and the
    // venue card that trail a finished ad must not come up over it.
    [Fact]
    public async Task LoadAsync_WhileAnAdIsPlaying_DoesNotBringBreakMusicBack()
    {
        await _service.PlayAdAsync(CreateAd());
        _breakMusic.ClearReceivedCalls();

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
    }

    // The clock ran the ad, and a stale duration would end the song at the ad's length instead.
    [Fact]
    public async Task LoadAsync_WhileAnAdIsPlaying_RunsTheSongForItsOwnLength()
    {
        await _service.PlayAdAsync(CreateAd(TimeSpan.FromMilliseconds(1)));

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.Equal(PlaybackState.Playing, _service.State);
        Assert.Same(performance, _service.CurrentPerformance);
    }

    // --- an ad and a song starting at the same moment take turns ---

    private static MediaStreamSession VoiceoverSession() => new()
    {
        Id = "voice",
        SourcePath = "/media/voiceover.mp3",
        PlaylistUrl = "http://host/media/voice/stream.m3u8",
        StartOffset = TimeSpan.Zero,
        Pitch = 0,
        Tempo = 0,
    };

    private bool StreamOpenedFor(string path) => _mediaStreams.ReceivedCalls()
        .Any(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.OpenAsync) && (string)c.GetArguments()[0]! == path);

    /// <summary>Holds the stream for <paramref name="path"/> opening until the test answers it.</summary>
    private TaskCompletionSource<MediaStreamSession> HoldTheStreamOpening(string path)
    {
        var opening = new TaskCompletionSource<MediaStreamSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaStreams.OpenAsync(path, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(_ => opening.Task);
        return opening;
    }

    /// <summary>A gap ad (a still with a voiceover) is still opening its voiceover when the host
    /// presses Play Next. The song waits for the ad's start, then cuts the ad and is played: the
    /// screen is told to play it, the voiceover is not left under it, and it runs its own length.</summary>
    [Fact]
    public async Task AnAdStarting_ASongLoadedMeanwhile_WaitsItsTurnAndIsPlayed()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        var opening = HoldTheStreamOpening("/media/voiceover.mp3");

        var ad = _service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateStillAd(), Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10),
        });
        await WaitUntilAsync(() => StreamOpenedFor("/media/voiceover.mp3"));

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        var load = _service.LoadAsync(performance, media);

        // Nothing here waits for real time: a load that did not wait its turn would ask the gate
        // before LoadAsync returned, since everything ahead of that answers at once.
        await _mediaGate.DidNotReceive().EvaluateAsync(Arg.Any<MediaAction>(), media, Arg.Any<CancellationToken>());
        Assert.False(load.IsCompleted, "the song's load went ahead while the ad was still starting");

        opening.SetResult(VoiceoverSession());
        await ad.WaitAsync(TimeSpan.FromSeconds(5));
        await load.WaitAsync(TimeSpan.FromSeconds(5));

        _screenServer.ClearReceivedCalls();
        await _service.PlayAsync();

        Assert.Same(performance, _service.CurrentPerformance);
        Assert.False(_service.IsPlayingAd);
        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PlayCommand>());
        await _mediaStreams.Received().CloseAsync("voice");

        // Past the ad's ten seconds the song plays on.
        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();
        Assert.Same(performance, _service.CurrentPerformance);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
    }

    /// <summary>The megaphone pressed while a song's load is putting the bed down (before anything
    /// says a song is loaded) is refused at once, not after the load: the song is played, and ends
    /// as a song.</summary>
    [Fact]
    public async Task ASongLoading_AnAdAskedForMeanwhile_IsRefusedAndTheSongPlays()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        var suspending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _breakMusic.SuspendAsync(Arg.Any<CancellationToken>()).Returns(_ => suspending.Task);

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromSeconds(30);
        var load = _service.LoadAsync(performance, media);
        await WaitUntilAsync(() => _breakMusic.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IBreakMusicService.SuspendAsync)));
        Assert.Null(_service.CurrentPerformance);
        Assert.True(((ISongLoading)_service).SongIsLoading);   // what the ad service asks before choosing

        Assert.False(await _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(10) })
            .WaitAsync(TimeSpan.FromSeconds(5)));

        suspending.SetResult();
        await load.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(((ISongLoading)_service).SongIsLoading);
        await _service.PlayAsync();

        Assert.False(_service.IsPlayingAd);
        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PlayCommand>());

        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();
        Assert.Same(performance, _service.CurrentPerformance);

        _clock.Advance(TimeSpan.FromSeconds(20));
        await _service.TickAsync();
        await _performanceService.Received(1).DequeueAsync(performance.SingerId, performance.Id);
        _queueService.Received().UnlockTopSlot();
    }

    /// <summary>A video ad is still opening when the host starts a song, and then its file turns out
    /// to be gone. The failure ends only the ad: the song is not stopped, dequeued or announced as
    /// ended, so a caller holding its own lock across the ad (as the ad service does, with its gap
    /// handler waiting on that lock) gets its answer back.</summary>
    [Fact]
    public async Task AnAdStarting_ASongLoadedMeanwhile_TheAdFails_TheSongIsKept()
    {
        var spot = CreateAd();
        var opening = HoldTheStreamOpening(spot.FilePath);

        var callersLock = new SemaphoreSlim(1, 1);
        var ended = 0;
        _service.PerformanceEnded += (_, gap) =>
        {
            Interlocked.Increment(ref ended);
            gap.Fill(Task.Run(async () =>
            {
                await callersLock.WaitAsync();
                callersLock.Release();
            }));
        };

        await callersLock.WaitAsync();
        var pressed = Task.Run(async () =>
        {
            try { return await _service.PlayAdAsync(spot); }
            finally { callersLock.Release(); }
        });
        await WaitUntilAsync(() => StreamOpenedFor(spot.FilePath));

        var (performance, media) = CreatePerformance();
        var load = _service.LoadAsync(performance, media);
        await WaitForAsync(() => _service.CurrentPerformance is not null);

        opening.SetException(new FileNotFoundException("gone", spot.FilePath));

        await Assert.ThrowsAsync<KHostException>(() => pressed.WaitAsync(TimeSpan.FromSeconds(3)));
        await load.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Same(performance, _service.CurrentPerformance);
        Assert.Equal(0, ended);
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());

        // Nothing stopped the screen once the song had gone to it.
        var sent = Broadcasts();
        Assert.DoesNotContain(sent.Skip(sent.FindLastIndex(c => c is LoadMediaCommand)), c => c is StopCommand);

        _screenServer.ClearReceivedCalls();
        await _service.PlayAsync();
        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<PlayCommand>());
    }

    /// <summary>An ad's clock runs out just as the host's load goes out. The end the clock began is
    /// the ad's: it neither ends the song that slipped in, unlocks its slot nor clears it.</summary>
    [Fact]
    public async Task AnAdEndingOnItsClock_ASongLoadedMeanwhile_IsNotEnded()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) });

        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _screenServer.BroadcastCommandAsync(Arg.Any<StopCommand>()).Returns(_ => stopping.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => Broadcasts().Any(c => c is StopCommand));

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);
        performance.Pitch = 2;
        await _service.LoadAsync(performance, media).WaitAsync(TimeSpan.FromSeconds(5));
        _queueService.ClearReceivedCalls();

        // The clock's own timer may be the tick that took the end, so its finish is waited on, not the tick.
        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        stopping.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(performance, _service.CurrentPerformance);
        Assert.Same(media, _service.CurrentMedia);
        Assert.Equal(2, _service.Pitch);
        _queueService.DidNotReceive().UnlockTopSlot();
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());

        await _service.PlayAsync();
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>The same with a singer's song ending on its clock as the next one loads: the song
    /// that ended is wrapped up (dequeued, rotated) and the one that slipped in is left loaded.</summary>
    [Fact]
    public async Task ASongEndingOnItsClock_TheNextSongLoadedMeanwhile_EndsOnlyTheFirst()
    {
        var (first, _) = await PlayingAsync(TimeSpan.FromSeconds(10));

        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _screenServer.BroadcastCommandAsync(Arg.Any<StopCommand>()).Returns(_ => stopping.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => Broadcasts().Any(c => c is StopCommand));

        var (next, nextMedia) = CreatePerformance();
        await _service.LoadAsync(next, nextMedia).WaitAsync(TimeSpan.FromSeconds(5));
        _queueService.ClearReceivedCalls();

        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        stopping.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await _performanceService.Received(1).DequeueAsync(first.SingerId, first.Id);
        await _performanceService.DidNotReceive().DequeueAsync(next.SingerId, next.Id);
        Assert.Same(next, _service.CurrentPerformance);
        Assert.Same(nextMedia, _service.CurrentMedia);
        _queueService.DidNotReceive().UnlockTopSlot();
    }

    /// <summary>An ad's clock runs out as the megaphone starts another: the second ad is left
    /// playing, not cleared by the first one's end.</summary>
    [Fact]
    public async Task AnAdEndingOnItsClock_AnotherAdStartedMeanwhile_IsLeftPlaying()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) });

        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _screenServer.BroadcastCommandAsync(Arg.Any<StopCommand>()).Returns(_ => stopping.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => Broadcasts().Any(c => c is StopCommand));

        var still = CreateStillAd();
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = still, Duration = TimeSpan.FromSeconds(10) }));

        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        stopping.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(_service.IsPlayingAd);
        Assert.Same(still, _service.CurrentMedia);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>The megaphone pressed again while an ad is still starting, with the host's Play Next
    /// already waiting behind it: the song has the next turn, and the second ad is refused rather
    /// than played over it.</summary>
    [Fact]
    public async Task AnAdStarting_ASecondAdAndASongWaiting_TheSecondAdIsRefused()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        var opening = HoldTheStreamOpening("/media/voiceover.mp3");

        var first = _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) });
        await WaitUntilAsync(() => StreamOpenedFor("/media/voiceover.mp3"));

        var second = _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(10) });
        var (performance, media) = CreatePerformance();
        var load = _service.LoadAsync(performance, media);

        opening.SetResult(VoiceoverSession());
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(5)));
        await load.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(performance, _service.CurrentPerformance);
        Assert.False(_service.IsPlayingAd);
    }

    // --- the screen lost during an ad ---

    /// <summary>One ad of each shape the playlist can make.</summary>
    private static AdPlayback AdOfKind(string kind) => kind switch
    {
        "still" => new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(10) },
        "still+voiceover" => new AdPlayback { Visual = CreateStillAd(), Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) },
        "video" => new AdPlayback { Visual = CreateAd(TimeSpan.FromSeconds(10)), Duration = TimeSpan.FromSeconds(10) },
        "sound only" => new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) },
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The screen closes or crashes while an ad is up. Nothing would ever end an ad parked
    /// at its start, so it ends as a finished one does: the bed back, no dequeue or rotation, and
    /// the console told; the screen reopened then shows no ad.</summary>
    [Theory]
    [InlineData("still")]
    [InlineData("still+voiceover")]
    [InlineData("video")]
    [InlineData("sound only")]
    public async Task ScreenLostMidAd_EndsTheAdAsAFinishedOneDoes(string kind)
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        Assert.True(await _service.PlayAdAsync(AdOfKind(kind)));
        _breakMusic.ClearReceivedCalls();
        var announced = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref announced));

        ConnectScreens(0);
        RaiseScreenDisconnected();
        await WaitForAsync(() => Volatile.Read(ref announced) > 0);

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.Null(_service.CurrentMedia);
        Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());
        Assert.True(announced > 0, "the console was never told the ad ended");

        // Whatever the ad opened (its video's encode, its voiceover) is closed.
        if (kind is not "still")
            await _mediaStreams.Received().CloseAsync("stream-1");

        ConnectScreens(1);
        RaiseScreenConnected();
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _service.TickAsync();
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>Another display still carrying the room keeps the ad running.</summary>
    [Fact]
    public async Task ScreenLostMidAd_AnotherDisplayStillUp_TheAdRunsOn()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        Assert.True(await _service.PlayAdAsync(AdOfKind("still")));

        _display.ConnectedDeviceId.Returns("Living Room TV");
        ConnectScreens(0);
        RaiseScreenDisconnected();

        // The news reaches playback off a background task; this runs the same check and waits for it,
        // so a loss that would end the ad has ended it by the assert below.
        await _service.SyncDisplaySessionAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>An ad a plugin paused is ended the same way: paused, nothing would resume it either.</summary>
    [Fact]
    public async Task ScreenLostMidAd_ThePausedAd_IsEndedToo()
    {
        Assert.True(await _service.PlayAdAsync(AdOfKind("sound only")));
        await _service.PauseAsync();

        ConnectScreens(0);
        RaiseScreenDisconnected();
        await WaitForAsync(() => !_service.IsPlayingAd);

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    // --- the host stops an ad ---

    /// <summary>Stop pressed on an ad (the console's Stop, the ordinary StopAsync) fades it over the
    /// venue's Stop fade, its voiceover with it, and then does exactly what follows a finished ad:
    /// break music back, no dequeue or rotation, and the console told so the auto announce runs.</summary>
    [Theory]
    [InlineData("still")]
    [InlineData("still+voiceover")]
    [InlineData("video")]
    [InlineData("sound only")]
    public async Task StopAsync_AnAd_FadesOutThenEndsAsAFinishedAdDoes(string kind)
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        var fade = TimeSpan.FromMilliseconds(300);
        var service = MakeService(fade);
        var ad = AdOfKind(kind);
        Assert.True(await service.PlayAdAsync(ad));
        _breakMusic.ClearReceivedCalls();
        _screenServer.ClearReceivedCalls();
        var announced = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref announced));

        await StopThroughFadeAsync(service, fade);

        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Is<StopCommand>(c => c.FadeDuration == fade));
        if (ad.Audio is not null)
            await _screenServer.Received(1).BroadcastCommandAsync(Arg.Is<StopBackgroundCommand>(c => c.FadeDuration == fade));

        Assert.False(service.IsPlayingAd);
        Assert.Null(service.CurrentMedia);
        Assert.IsType<PlaybackProgram.Idle>(service.CurrentProgram);
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
        await _performanceService.DidNotReceive().DequeueAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _queueService.DidNotReceive().RotateQueueAsync(Arg.Any<Guid>());
        Assert.True(announced > 0, "the console was never told the ad ended");
    }

    /// <summary>A Stop landing while an ad is still starting (its voiceover or video opening) leaves
    /// it to its start, which ends it on its own: stopped there, the start carried on into an ad
    /// with nothing left to end it.</summary>
    [Fact]
    public async Task StopAsync_WhileAnAdIsStillStarting_LeavesTheAdToRunOut()
    {
        var opening = HoldTheStreamOpening("/media/voiceover.mp3");
        var ad = _service.PlayAdAsync(AdOfKind("sound only"));
        await WaitUntilAsync(() => StreamOpenedFor("/media/voiceover.mp3"));

        await _service.StopAsync();

        opening.SetResult(VoiceoverSession());
        Assert.True(await ad.WaitAsync(TimeSpan.FromSeconds(5)));

        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
    }

    /// <summary>The host presses the megaphone during an ad, then Stop while the first ad is cut and
    /// the second not yet up (the bed still suspending, the screen slow to take a stop). The Stop is
    /// ignored like any Stop during an ad's start: taken, it ended the new ad mid-start and the start
    /// carried on into a Playing clock with nothing up and its voiceover never closed.</summary>
    [Fact]
    public async Task StopAsync_WhileAnAdReplacesAnother_LeavesTheNewAdToRunOut()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) }));

        var bed = (KHost.Domain.Services.BreakMusic.IYieldsTheBackgroundChannel)_breakMusic;
        var suspending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.SuspendForBackgroundAudioAsync(Arg.Any<CancellationToken>()).Returns(_ => suspending.Task);
        var voice2 = CreateAudio();
        voice2.FilePath = "/media/voice2.mp3";
        var opening = HoldTheStreamOpening(voice2.FilePath);

        var second = _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Audio = voice2, Duration = TimeSpan.FromSeconds(10) });
        await WaitUntilAsync(() => bed.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(KHost.Domain.Services.BreakMusic.IYieldsTheBackgroundChannel.SuspendForBackgroundAudioAsync)));
        Assert.False(_service.IsPlayingAd);

        var stopSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _screenServer.BroadcastCommandAsync(Arg.Any<StopCommand>()).Returns(_ => stopSent.Task);
        var stop = _service.StopAsync();

        suspending.SetResult();
        await WaitUntilAsync(() => StreamOpenedFor(voice2.FilePath));
        stopSent.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        opening.SetResult(VoiceoverSession());
        Assert.True(await second.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.True(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Playing, _service.State);
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<StopCommand>());

        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
        await _mediaStreams.Received().CloseAsync("voice");
    }

    // --- an ad replacing a video ad ---

    /// <summary>The megaphone pressed during a video ad, the next entry a still. The video is stopped
    /// on the main channel and its encode closed before the still goes up, and a report from it still
    /// in flight (or anything else the main channel says) does not run the still's clock.</summary>
    [Fact]
    public async Task PlayAdAsync_AStillOverAVideoAd_StopsTheVideo_AndItsReportsDoNotEndTheStill()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        // A 30 s video ad, 15 s in by the screen's reports.
        Assert.True(await _service.PlayAdAsync(CreateAd(TimeSpan.FromSeconds(30))));
        _clock.Advance(TimeSpan.FromSeconds(15));
        RaiseScreenReport(position: TimeSpan.FromSeconds(15));
        await _service.TickAsync();
        Assert.True(_service.IsPlayingAd);
        _screenServer.ClearReceivedCalls();

        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(10) }));
        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>());

        await _screenServer.Received(1).BroadcastCommandAsync(Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.Zero));
        await _mediaStreams.Received().CloseAsync("stream-1");

        // The page's report of the video's playhead, as it sent every second.
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        RaiseScreenReport(position: TimeSpan.FromSeconds(15.5));
        await _service.TickAsync();

        Assert.True(_service.IsPlayingAd);

        // The still runs its own ten seconds.
        _clock.Advance(TimeSpan.FromSeconds(10));
        await _service.TickAsync();
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>The same with a sound-only ad: the video's own end, reported after the replacement,
    /// does not cut the voiceover short.</summary>
    [Fact]
    public async Task PlayAdAsync_ASoundOnlyAdOverAVideoAd_TheVideosEndDoesNotEndIt()
    {
        Assert.True(await _service.PlayAdAsync(CreateAd(TimeSpan.FromSeconds(20))));
        var videoUrl = LastBroadcast<LoadMediaCommand>()!.StreamUrl;
        _clock.Advance(TimeSpan.FromSeconds(18));
        RaiseScreenReport(position: TimeSpan.FromSeconds(18));
        await _service.TickAsync();

        Assert.True(await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(TimeSpan.FromSeconds(30)), Duration = TimeSpan.FromSeconds(30) }));
        await _screenServer.Received().BroadcastCommandAsync(Arg.Is<StopCommand>(c => c.FadeDuration == TimeSpan.Zero));

        _clock.Advance(TimeSpan.FromSeconds(2));
        RaiseScreenReport(hasEnded: true, position: TimeSpan.FromSeconds(20), sampledAtUtc: Now, streamUrl: videoUrl);
        await ConclusionsAsync();

        Assert.True(_service.IsPlayingAd);
    }

    /// <summary>A video replacing a video is handed over by its own load (no stop in between), and
    /// a picture replacing a picture has nothing on the main channel to stop.</summary>
    [Theory]
    [InlineData("video", "video")]
    [InlineData("still", "video")]
    [InlineData("still", "still")]
    [InlineData("still+voiceover", "sound only")]
    public async Task PlayAdAsync_OverAnAdWithNothingToStop_SendsNoStop(string first, string second)
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        Assert.True(await _service.PlayAdAsync(AdOfKind(first)));
        _screenServer.ClearReceivedCalls();

        Assert.True(await _service.PlayAdAsync(AdOfKind(second)));

        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<StopCommand>());
        Assert.True(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Playing, _service.State);
        if (second == "video")
            await _screenServer.Received(1).BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
    }

    // --- a video ad runs to its own end ---

    /// <summary>An entry shorter than its video no longer cuts it: the video runs on past the entry's
    /// ten seconds, and ends with the video, on the screen's own end.</summary>
    [Fact]
    public async Task AVideoAd_TheEntryShorterThanTheVideo_RunsToTheVideosEnd()
    {
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateAd(TimeSpan.FromSeconds(30)), Duration = TimeSpan.FromSeconds(10) }));

        _clock.Advance(TimeSpan.FromSeconds(11));
        RaiseScreenReport(position: TimeSpan.FromSeconds(11));
        await _service.TickAsync();
        Assert.True(_service.IsPlayingAd);

        _clock.Advance(TimeSpan.FromSeconds(19));
        RaiseScreenEnded();
        await ConclusionsAsync();
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>With a display that never reports, the clock is the fallback, and it runs the video
    /// to the video's own length rather than the entry's.</summary>
    [Fact]
    public async Task AVideoAd_NothingReports_TheClockEndsItAtTheVideosLength()
    {
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateAd(TimeSpan.FromSeconds(30)), Duration = TimeSpan.FromSeconds(10) }));

        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();
        Assert.True(_service.IsPlayingAd);

        _clock.Advance(TimeSpan.FromSeconds(20));
        await _service.TickAsync();
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>An entry longer than its video never holds a finished video up: on a display that
    /// reports no end, the clock ends it at the video's length, not the entry's.</summary>
    [Fact]
    public async Task AVideoAd_TheEntryLongerThanTheVideo_EndsAtTheVideosEnd()
    {
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateAd(TimeSpan.FromSeconds(10)), Duration = TimeSpan.FromSeconds(30) }));

        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>A video's own length is what it runs for, so an entry that gave it none is no reason to refuse it.</summary>
    [Fact]
    public async Task AVideoAd_TheEntryGaveNoDuration_IsStillPlayed()
    {
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateAd(TimeSpan.FromSeconds(20)), Duration = TimeSpan.Zero }));
        Assert.True(_service.IsPlayingAd);
    }

    /// <summary>A separate voiceover longer than its video is cut when the video ends (the video's
    /// end is the ad's end).</summary>
    [Fact]
    public async Task AVideoAd_AVoiceoverLongerThanTheVideo_IsCutWhenTheVideoEnds()
    {
        Assert.True(await _service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateAd(TimeSpan.FromSeconds(10)), Audio = CreateAudio(TimeSpan.FromSeconds(30)), Duration = TimeSpan.FromSeconds(30),
        }));
        _screenServer.ClearReceivedCalls();

        _clock.Advance(TimeSpan.FromSeconds(11));
        await _service.TickAsync();

        Assert.False(_service.IsPlayingAd);
        await _screenServer.Received().BroadcastCommandAsync(Arg.Any<StopBackgroundCommand>());
    }

    /// <summary>A stored length of zero is a length nobody read, as null is: the entry's Duration
    /// runs the video, or the line the host gave a Duration to would be refused for having none.</summary>
    [Fact]
    public async Task AVideoAdWhoseLengthReadsZero_RunsForTheEntrysDuration()
    {
        var ad = new AdPlayback { Visual = CreateAd(TimeSpan.Zero), Duration = TimeSpan.FromSeconds(10) };

        Assert.True(await _service.PlayAdAsync(ad));
        Assert.True(_service.IsPlayingAd);

        _clock.Advance(TimeSpan.FromSeconds(9));
        await _service.TickAsync();
        Assert.True(_service.IsPlayingAd);

        _clock.Advance(TimeSpan.FromSeconds(2));
        await _service.TickAsync();
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>A still, with or without a voiceover, keeps the entry's duration over any file's.</summary>
    [Theory]
    [InlineData("still")]
    [InlineData("still+voiceover")]
    [InlineData("sound only")]
    public async Task AnAdThatIsNotAVideo_RunsForTheEntrysDuration(string kind)
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        var shape = AdOfKind(kind);
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = shape.Visual, Audio = shape.Audio, Duration = TimeSpan.FromSeconds(20) }));

        _clock.Advance(TimeSpan.FromSeconds(19));
        await _service.TickAsync();
        Assert.True(_service.IsPlayingAd);

        _clock.Advance(TimeSpan.FromSeconds(2));
        await _service.TickAsync();
        Assert.False(_service.IsPlayingAd);
    }

    // --- break music after an ad, with a song loaded as it ends ---

    /// <summary>An ad with a voiceover ends on its clock and, while its voiceover is being handed
    /// back, the host's load goes out. The song put the bed down for itself, so the ad's end does not
    /// bring it back under the song.</summary>
    [Fact]
    public async Task AnAdEnding_ASongLoadedWhileItsVoiceoverIsHandedBack_LeavesTheBedDown()
    {
        await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10) });
        _breakMusic.ClearReceivedCalls();

        var handingBack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _screenServer.BroadcastCommandAsync(Arg.Any<StopBackgroundCommand>()).Returns(_ => handingBack.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => Broadcasts().Any(c => c is StopBackgroundCommand));

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media).WaitAsync(TimeSpan.FromSeconds(5));
        await _breakMusic.Received(1).SuspendAsync(Arg.Any<CancellationToken>());

        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        handingBack.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
        Assert.Same(performance, _service.CurrentPerformance);
    }

    [Fact]
    public async Task PlayAdAsync_WithNothingToShowOrPlay_IsRefused()
    {
        Assert.False(await _service.PlayAdAsync(new AdPlayback { Duration = TimeSpan.FromSeconds(5) }));
    }

    [Fact]
    public async Task PlayAdAsync_WithBrokenAudio_IsRefused()
    {
        var audio = CreateAudio();
        audio.Status = MediaStatus.Broken;

        Assert.False(await _service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateStillAd(),
            Audio = audio,
            Duration = TimeSpan.FromSeconds(5),
        }));

        Assert.False(_service.IsPlayingAd);
    }

    // A screen joining an idle host used to get nothing at all, so it sat on the bare "KHost"
    // placeholder while every other screen showed the venue's card.
    [Fact]
    public async Task ScreenConnecting_WhileIdle_ShowsTheVenueCard()
    {
        var brandingId = Guid.NewGuid();
        VenueBranding(brandingId);
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>());
    }

    [Fact]
    public async Task ScreenConnecting_WhileIdleWithNoBranding_ClearsTheScreen()
    {
        VenueBranding(null);
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<HideImageCommand>());
    }

    // A still is on the screen, not in a stream. Reloading it would try to open an ffmpeg
    // encode for a picture, which fails and leaves the joiner showing nothing.
    [Fact]
    public async Task ScreenConnecting_WhileAStillIsUp_ReshowsItWithoutOpeningAEncode()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        await _service.PlayAdAsync(CreateStillAd());
        _screenServer.ClearReceivedCalls();
        _mediaStreams.ClearReceivedCalls();

        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>());
        await _mediaStreams.DidNotReceive().OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(),
            Arg.Any<int>(), 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScreenConnecting_WhileASongIsLoaded_StillReloadsIt()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        _screenServer.ClearReceivedCalls();

        RaiseScreenConnected();

        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>());
    }

    // The screen holds no library, so the host's choice has to travel with the picture.
    [Fact]
    public async Task PlayAdAsync_AStill_SendsItsScalingWithTheImage()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");

        var still = CreateStillAd();
        still.ImageScaling = ImageScaling.Fill;

        await _service.PlayAdAsync(still);

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>(c => c.Scaling == ImageScaling.Fill));
    }

    [Fact]
    public async Task TheVenueCard_IsShownWithItsOwnScaling()
    {
        var brandingId = Guid.NewGuid();
        VenueBranding(brandingId);
        _mediaService.ReadAsync(brandingId).Returns(new Media
        {
            Id = brandingId,
            FilePath = "/media/brand.png",
            Title = "Venue Card",
            Status = MediaStatus.Ready,
            Format = "PNG",
            ImageScaling = ImageScaling.Stretch,
        });

        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await _service.TickAsync();

        Assert.True(await WaitForBroadcastAsync<ShowImageCommand>(c => c.Scaling == ImageScaling.Stretch));
    }

    [Theory]
    [InlineData(9, 6)]
    [InlineData(-9, -6)]
    [InlineData(3, 3)]
    public async Task SetPitch_ClampsToTheSupportedRange(int requested, int expected)
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        await _service.SetPitchAsync(requested);

        Assert.Equal(expected, _service.Pitch);
    }

    [Fact]
    public async Task SetPitch_ReopensTheEncodeAtThePlayhead_WithTheNewPitch()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(30));

        await _service.SetPitchAsync(2);

        // ffmpeg fixes its filter graph at process start, so only a fresh encode carries the
        // change; opening at the playhead is what stops the song restarting.
        Assert.True(await WaitForStreamsOpenedAsync(2));
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.FromSeconds(30), 2, 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A pause landing while the new encode starts must win: resuming afterwards plays
    /// the room a song the console shows as paused.</summary>
    [Fact]
    public async Task SetPitch_HostPausesWhileTheStreamRebuilds_DoesNotResume()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        var gate = new TaskCompletionSource();
        _screenServer.BroadcastCommandAsync(Arg.Any<IScreenCommand>()).Returns(async call =>
        {
            if (call.Arg<IScreenCommand>() is LoadMediaCommand)
                await gate.Task;
        });
        _screenServer.ClearReceivedCalls();

        await _service.SetPitchAsync(2);

        // Parked on the new stream's load, before the decision to resume.
        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>());

        await _service.PauseAsync();

        // The rebuild announces on its way out, which is the end of everything it sends.
        var finished = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => Interlocked.Increment(ref finished));
        gate.SetResult();
        await WaitForAsync(() => Volatile.Read(ref finished) > 0);

        Assert.True(Volatile.Read(ref finished) > 0);
        Assert.Equal(PlaybackState.Paused, _service.State);
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<PlayCommand>());
    }

    [Fact]
    public async Task SetPitch_SendsTheNewStreamToTheScreens_AndKeepsPlaying()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetPitchAsync(-2);

        Assert.True(await WaitForStreamsOpenedAsync(2));

        // The screens hold no decoder: without the new URL they sit on the stream that just died.
        var load = LastBroadcast<LoadMediaCommand>();
        Assert.NotNull(load);
        Assert.Equal("http://host/media/stream-2/stream.m3u8", load.StreamUrl);
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    [Fact]
    public async Task SetPitch_ClosesThePreviousEncode()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetPitchAsync(1);

        Assert.True(await WaitForStreamsOpenedAsync(2));

        // Two ffmpegs on one song is the cost of every key change, all night.
        await _mediaStreams.Received().CloseAsync("stream-1");
    }

    [Fact]
    public async Task SetPitch_LeavesAPausedSongPaused()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.PauseAsync();

        await _service.SetPitchAsync(4);

        Assert.True(await WaitForStreamsOpenedAsync(2));

        // Rebuilding the stream must not start the song over the top of a host who paused it.
        Assert.Equal(PlaybackState.Paused, _service.State);
    }

    [Fact]
    public async Task SetPitch_DoesNotOpenAEncode_WhenNothingIsLoaded()
    {
        await _service.SetPitchAsync(3);

        Assert.Equal(3, _service.Pitch);
        Assert.False(await WaitForStreamsOpenedAsync(1, attempts: 10));
    }

    [Fact]
    public async Task SetPitch_DoesNothing_WhenTheValueHasNotChanged()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));

        await _service.SetPitchAsync(2);

        // A repeat press on a clamped end must not cost the song another hole.
        Assert.False(await WaitForStreamsOpenedAsync(3, attempts: 10));
    }

    [Fact]
    public async Task SetPitch_AnnouncesBeforeTheEncodeIsRebuilt()
    {
        // A settle long enough that the reopen cannot have run: the announcement under test is
        // the one landing before ffmpeg is touched.
        using var _service = MakeService(TimeSpan.Zero, TimeSpan.FromSeconds(30));
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        var announcements = 0;
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => announcements++);

        await _service.SetPitchAsync(5);

        // Waiting out the settle would leave the readout a beat behind every press.
        Assert.Equal(1, announcements);
        Assert.Equal(5, _service.Pitch);
    }

    [Fact]
    public async Task SetPitch_CollapsesRepeatedPresses_IntoOneReopen()
    {
        // The only test that uses a real delay: the collapsing is what it is measuring.
        using var service = MakeService(TimeSpan.Zero, TimeSpan.FromMilliseconds(200));
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await service.SetPitchAsync(1);
        await service.SetPitchAsync(2);
        await service.SetPitchAsync(3);

        Assert.True(await WaitForStreamsOpenedAsync(2));
        await Task.Delay(300);

        // Three presses, one hole in the song, and it lands on the key the host settled on.
        Assert.Equal(2, _streamsOpened);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, Arg.Any<TimeSpan>(), 3, 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Load_DoesNotCarryTheKeyToTheNextSinger()
    {
        var (firstPerformance, firstMedia) = CreatePerformance();
        await _service.LoadAsync(firstPerformance, firstMedia);
        await _service.SetPitchAsync(4);

        var (nextPerformance, nextMedia) = CreatePerformance();
        await _service.LoadAsync(nextPerformance, nextMedia);

        // The next performance brings its own key rather than inheriting the console's.
        Assert.Equal(0, _service.Pitch);
        await _mediaStreams.Received().OpenAsync(
            nextMedia.FilePath, TimeSpan.Zero, 0, 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Stop_ResetsThePitch()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SetPitchAsync(-3);

        await _service.StopAsync();

        Assert.Equal(0, _service.Pitch);
    }

    [Fact]
    public async Task Load_TakesTheKeyFromThePerformance()
    {
        var (performance, media) = CreatePerformance();
        performance.Pitch = -3;

        await _service.LoadAsync(performance, media);

        // A performance re-queued from history carries the key it was sung in.
        Assert.Equal(-3, _service.Pitch);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.Zero, -3, 0, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetPitch_RecordsTheKeyOnThePerformance()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetPitchAsync(-2);

        // The history is read back from the row; a key not written there is lost at song end.
        await _performanceService.Received().UpdateAsync(
            Arg.Is<Performance>(p => p.Id == performance.Id && p.Pitch == -2));
    }

    [Fact]
    public async Task SetPitch_RecordsTheKeyBeforeTheSettleElapses()
    {
        // A song that ends inside the settle window must not lose the key the singer just found.
        using var _service = MakeService(TimeSpan.Zero, TimeSpan.FromSeconds(30));
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetPitchAsync(4);

        await _performanceService.Received().UpdateAsync(
            Arg.Is<Performance>(p => p.Pitch == 4));
        Assert.Equal(1, _streamsOpened);
    }

    [Fact]
    public async Task SetPitch_RecordsNothing_ForAnAd()
    {
        var ad = new Media
        {
            Id = Guid.NewGuid(),
            FilePath = "/media/ad.mp4",
            Title = "Ad",
            Status = MediaStatus.Ready,
            Duration = TimeSpan.FromSeconds(20),
        };
        await _service.PlayAdAsync(ad);

        await _service.SetPitchAsync(3);

        // An ad is nobody's turn and nobody's key, and it has no row to write one on.
        await _performanceService.DidNotReceive().UpdateAsync(Arg.Any<Performance>());
    }

    [Theory]
    [InlineData(80, 50)]
    [InlineData(-80, -50)]
    [InlineData(-25, -25)]
    public async Task SetTempo_ClampsToTheSupportedRange(int requested, int expected)
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);

        await _service.SetTempoAsync(requested);

        Assert.Equal(expected, _service.Tempo);
    }

    [Fact]
    public async Task SetTempo_ReopensTheEncodeAtTheNewTempo()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(30));

        await _service.SetTempoAsync(-20);

        Assert.True(await WaitForStreamsOpenedAsync(2));
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.FromSeconds(30), 0, -20, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetTempo_AndSetPitchTogether_CostOneReopen()
    {
        using var service = MakeService(TimeSpan.Zero, TimeSpan.FromMilliseconds(200));
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await service.SetPitchAsync(2);
        await service.SetTempoAsync(-10);

        Assert.True(await WaitForStreamsOpenedAsync(2));
        await Task.Delay(300);

        // One settle covers both, or finding a key and then a speed takes two holes in the song.
        Assert.Equal(2, _streamsOpened);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, Arg.Any<TimeSpan>(), 2, -10, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScreenReport_ExtrapolatesSongTimeByTheTempo()
    {
        var (performance, media) = CreatePerformance();
        performance.Tempo = 50;
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromSeconds(2));

        RaiseScreenState(TimeSpan.FromSeconds(60), sampledAgo: TimeSpan.FromSeconds(2));

        // The report is two seconds old in wall time, and at 1.5x the song moved three seconds in
        // it. Extrapolating one-to-one would leave the host's playhead a second behind the room.
        Assert.Equal(TimeSpan.FromSeconds(63), _service.Position);
    }

    [Fact]
    public async Task Load_TellsTheScreenTheTempo()
    {
        var (performance, media) = CreatePerformance();
        performance.Tempo = -30;

        await _service.LoadAsync(performance, media);

        // The page counts stream seconds, so it cannot recover song time without this.
        Assert.Equal(-30, LastBroadcast<LoadMediaCommand>()?.Tempo);
    }

    [Fact]
    public async Task Load_TellsTheReceiverTheTempo()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");

        var (performance, media) = CreatePerformance();
        performance.Tempo = -30;

        await _service.LoadAsync(performance, media);

        // It keeps its own clock in stream seconds, so it cannot recover song time without this.
        await _display.Received(1).LoadAsync(
            Arg.Is<DisplayLoad>(c => c.Tempo == -30), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Load_TakesTheTempoFromThePerformance()
    {
        var (performance, media) = CreatePerformance();
        performance.Tempo = -40;

        await _service.LoadAsync(performance, media);

        Assert.Equal(-40, _service.Tempo);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.Zero, 0, -40, Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetTempo_RecordsTheSpeedOnThePerformance()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetTempoAsync(15);

        await _performanceService.Received().UpdateAsync(
            Arg.Is<Performance>(p => p.Id == performance.Id && p.Tempo == 15));
    }

    [Fact]
    public async Task Load_FindsTheVoicesInAMultiTrackFile()
    {
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);

        await _service.LoadAsync(performance, media);

        Assert.Equal(3, _service.AudioTracks.Count);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.Zero, 0, 0,
            Arg.Is<AudioMix?>(m => m != null && m.IsMixable), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Load_MixesNothing_ForAnOrdinarySingleTrackSong()
    {
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);

        // Most songs are this. A graph built for one stream is only more ways to fail.
        Assert.Empty(_service.AudioTracks);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.Zero, 0, 0, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Load_StartsWithTheLeadVocalOutOfTheWay()
    {
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);

        await _service.LoadAsync(performance, media);

        // The singer is there to replace it.
        Assert.Equal(0, _service.LeadVolume);
    }

    [Fact]
    public async Task Load_TakesTheBackingLevelFromTheVenue_WhenNobodyHasMixedIt()
    {
        using var service = MakeService(TimeSpan.Zero, defaultBackingVolume: 65);
        var (performance, media) = CreatePerformance();
        performance.BackingVolume = null;

        await service.LoadAsync(performance, media);

        Assert.Equal(65, service.BackingVolume);
    }

    /// <summary>Read as each song loads: a venue saved (or another selected) between songs gives the
    /// next song its level.</summary>
    [Fact]
    public async Task Load_TheVenuesDefaultChangedSinceTheLastSong_TheNextSongTakesIt()
    {
        using var service = MakeService(TimeSpan.Zero, defaultBackingVolume: 65);
        var (first, firstMedia) = CreatePerformance();
        first.BackingVolume = null;
        await service.LoadAsync(first, firstMedia);

        _venue!.Settings.DefaultBackingVolume = 30;
        var (second, secondMedia) = CreatePerformance();
        second.BackingVolume = null;
        await service.LoadAsync(second, secondMedia);

        Assert.Equal(30, service.BackingVolume);
    }

    /// <summary>A venue that never chose, or none selected, starts the backing at full, as App
    /// Settings always did; a hand-edited level past a fader's range is held to it.</summary>
    [Theory]
    [InlineData(false, null, 100)]
    [InlineData(true, null, 100)]
    [InlineData(true, 140, 100)]
    [InlineData(true, -5, 0)]
    public async Task Load_AnUnmixedSong_WithNoLevelOfTheVenuesOwn_StartsAtFull(bool venueSelected, int? saved, int expected)
    {
        if (!venueSelected) _venue = null;
        using var service = MakeService(TimeSpan.Zero);
        if (_venue is not null) _venue.Settings.DefaultBackingVolume = saved;
        var (performance, media) = CreatePerformance();
        performance.BackingVolume = null;

        await service.LoadAsync(performance, media);

        Assert.Equal(expected, service.BackingVolume);
    }

    [Fact]
    public async Task Load_PrefersTheLevelTheSongWasSungAt_OverTheSetting()
    {
        using var service = MakeService(TimeSpan.Zero, defaultBackingVolume: 65);
        var (performance, media) = CreatePerformance();
        performance.LeadVolume = 40;
        performance.BackingVolume = 20;

        await service.LoadAsync(performance, media);

        // A performance re-queued from history comes back mixed the way it was sung.
        Assert.Equal(40, service.LeadVolume);
        Assert.Equal(20, service.BackingVolume);
    }

    [Theory]
    [InlineData(140, 100)]
    [InlineData(-20, 0)]
    [InlineData(35, 35)]
    public async Task SetLeadVolume_ClampsToWhatAFaderCanAsk(int requested, int expected)
    {
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);
        await _service.LoadAsync(performance, media);

        await _service.SetLeadVolumeAsync(requested);

        Assert.Equal(expected, _service.LeadVolume);
    }

    [Fact]
    public async Task SetLeadVolume_ReopensTheEncodeWithTheNewMix()
    {
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetLeadVolumeAsync(70);

        Assert.True(await WaitForStreamsOpenedAsync(2));
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, Arg.Any<TimeSpan>(), 0, 0,
            Arg.Is<AudioMix?>(m => m != null && m.LeadVolume == 70), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetVolumes_RecordThemOnThePerformance()
    {
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetLeadVolumeAsync(25);
        await _service.SetBackingVolumeAsync(75);

        await _performanceService.Received().UpdateAsync(
            Arg.Is<Performance>(p => p.LeadVolume == 25 && p.BackingVolume == 75));
    }

    [Fact]
    public async Task SetVolumes_AndSetPitch_CostOneReopen()
    {
        using var service = MakeService(TimeSpan.Zero, TimeSpan.FromMilliseconds(200));
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await service.SetLeadVolumeAsync(30);
        await service.SetBackingVolumeAsync(60);
        await service.SetPitchAsync(2);

        Assert.True(await WaitForStreamsOpenedAsync(2));
        await Task.Delay(300);

        // One settle covers the whole panel, or balancing a mix punches a hole per fader.
        Assert.Equal(2, _streamsOpened);
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, Arg.Any<TimeSpan>(), 2, 0,
            Arg.Is<AudioMix?>(m => m != null && m.LeadVolume == 30 && m.BackingVolume == 60),
            Arg.Any<CancellationToken>());
    }

    /// <summary>Tracks are read from the file the library row points at, which is the file that plays.
    /// </summary>
    [Fact]
    public async Task LoadAsync_ReadsItsTracksFromTheRow()
    {
        var (performance, media) = CreatePerformance();
        GiveThreeTracks(media);

        await _service.LoadAsync(performance, media);

        Assert.Equal(3, _service.AudioTracks.Count);
        await _audioTracks.Received(1).ReadTracksAsync(media.FilePath, Arg.Any<CancellationToken>());
    }

    /// <summary>Named and ordered as the real files are: music, then backing, then lead.</summary>
    // --- a lead per singer ---

    /// <summary>A duet as a stems-and-lyrics format ships it: a lead for each singer, named by caption.</summary>
    private void GiveADuet(Media media) =>
        _audioTracks.ReadTracksAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<AudioTrack>>(
        [
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
            new AudioTrack(3, AudioTrackRole.Lead, "Lead Vocal (♀)") { Voice = "♀" },
        ]);

    [Fact]
    public async Task Load_StartsEverySingersLeadOutOfTheWay()
    {
        var (performance, media) = CreatePerformance();
        GiveADuet(media);

        await _service.LoadAsync(performance, media);

        Assert.Equal(new Dictionary<string, int> { ["♂"] = 0, ["♀"] = 0 }, _service.VoiceVolumes);
    }

    [Fact]
    public async Task Load_TakesEachSingersLevelFromHowItWasSung()
    {
        var (performance, media) = CreatePerformance();
        performance.VoiceVolumes = new() { ["♀"] = 45, ["gone"] = 80 };
        GiveADuet(media);

        await _service.LoadAsync(performance, media);

        // Only the voices this file has; a level for a singer it does not carry has nothing to ride.
        Assert.Equal(new Dictionary<string, int> { ["♂"] = 0, ["♀"] = 45 }, _service.VoiceVolumes);
    }

    [Fact]
    public async Task Load_HandsTheRendererEachSingersLevel()
    {
        var (performance, media) = CreatePerformance();
        performance.VoiceVolumes = new() { ["♂"] = 30 };
        GiveADuet(media);

        await _service.LoadAsync(performance, media);

        Assert.Equal(30, _renderer.LastRequest?.Mix?.VoiceVolumes?["♂"]);
    }

    /// <summary>A turn edited while it waited plays as it was set: every saved value reaches the
    /// encode, not only the key the queue shows.</summary>
    [Fact]
    public async Task Load_ATurnEditedWhileQueued_OpensAtEverySavedValue()
    {
        var (performance, media) = CreatePerformance();
        performance.Pitch = 2;
        performance.Tempo = -10;
        performance.BackingVolume = 35;
        performance.VoiceVolumes = new() { ["♀"] = 70 };
        GiveADuet(media);

        await _service.LoadAsync(performance, media);

        var request = _renderer.LastRequest!;
        Assert.Equal(2, request.Pitch);
        Assert.Equal(-10, request.Tempo);
        Assert.Equal(35, request.Mix?.BackingVolume);
        Assert.Equal(70, request.Mix?.VoiceVolumes?["♀"]);
        Assert.Equal(0, request.Mix?.VoiceVolumes?["♂"]);
    }

    [Fact]
    public async Task SetVoiceVolume_MovesOnlyThatSingersStem()
    {
        var (performance, media) = CreatePerformance();
        GiveADuet(media);
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Backing, AudioTrackRole.Lead, AudioTrackRole.Lead);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetVoiceVolumeAsync("♀", 60);

        var moved = LastBroadcast<SetStemVolumeCommand>();
        Assert.NotNull(moved);
        Assert.Equal(AudioTrackRole.Lead, moved.Role);
        Assert.Equal("♀", moved.Voice);
        Assert.Equal(60, moved.Volume);
        Assert.Equal(60, _service.VoiceVolumes["♀"]);
        Assert.Equal(0, _service.VoiceVolumes["♂"]);
        Assert.False(await WaitForStreamsOpenedAsync(1));
    }

    [Fact]
    public async Task SetLeadVolume_OnADuet_SendsTheLevelForTheUnnamedLeadOnly()
    {
        var (performance, media) = CreatePerformance();
        GiveADuet(media);
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetLeadVolumeAsync(40);

        // No voice on the level, so the screen leaves both singers' stems where they are.
        Assert.Null(LastBroadcast<SetStemVolumeCommand>()?.Voice);
    }

    [Fact]
    public async Task SetVoiceVolume_TheDisplayRefusesTheLevel_RebuildsWithThatSingersLevel()
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.DescribeTarget().Returns(new RenderTarget { MixesStems = true });
        _display.SetStemVolumeAsync(Arg.Any<StemLevel>(), Arg.Any<CancellationToken>()).Returns(false);
        RendererOffersStems(AudioTrackRole.Music, AudioTrackRole.Lead, AudioTrackRole.Lead);
        var (performance, media) = CreatePerformance();
        GiveADuet(media);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SetVoiceVolumeAsync("♂", 70);

        await _display.Received(1).SetStemVolumeAsync(
            Arg.Is<StemLevel>(l => l.Role == AudioTrackRole.Lead && l.Voice == "♂" && l.Volume == 70),
            Arg.Any<CancellationToken>());
        Assert.True(await WaitForDisplayLoadsAsync(2));
        Assert.Equal(70, _renderer.LastRequest?.Mix?.VoiceVolumes?["♂"]);
        Assert.Equal(0, _renderer.LastRequest?.Mix?.VoiceVolumes?["♀"]);
    }

    [Fact]
    public async Task SetVoiceVolume_ForASingerTheSongDoesNotHave_DoesNothing()
    {
        var (performance, media) = CreatePerformance();
        GiveADuet(media);
        await _service.LoadAsync(performance, media);
        _performanceService.ClearReceivedCalls();

        await _service.SetVoiceVolumeAsync("Nate Dogg", 50);

        Assert.False(_service.VoiceVolumes.ContainsKey("Nate Dogg"));
        await _performanceService.DidNotReceive().UpdateAsync(Arg.Any<Performance>());
    }

    [Theory]
    [InlineData(140, 100)]
    [InlineData(-20, 0)]
    public async Task SetVoiceVolume_ClampsToWhatAFaderCanAsk(int requested, int expected)
    {
        var (performance, media) = CreatePerformance();
        GiveADuet(media);
        await _service.LoadAsync(performance, media);

        await _service.SetVoiceVolumeAsync("♂", requested);

        Assert.Equal(expected, _service.VoiceVolumes["♂"]);
    }

    [Fact]
    public async Task SetVoiceVolume_RecordsEverySingersLevelOnThePerformance()
    {
        var (performance, media) = CreatePerformance();
        performance.VoiceVolumes = new() { ["kept"] = 15 };
        GiveADuet(media);
        await _service.LoadAsync(performance, media);

        await _service.SetVoiceVolumeAsync("♂", 35);

        // Merged: a voice this file does not carry keeps what it was sung at.
        await _performanceService.Received().UpdateAsync(Arg.Is<Performance>(p =>
            p.VoiceVolumes != null && p.VoiceVolumes["♂"] == 35 && p.VoiceVolumes["♀"] == 0
            && p.VoiceVolumes["kept"] == 15));
    }

    [Fact]
    public async Task Load_TwoLeadsForOneSinger_AreOneLevel()
    {
        var (performance, media) = CreatePerformance();
        _audioTracks.ReadTracksAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<AudioTrack>>(
        [
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
        ]);

        await _service.LoadAsync(performance, media);

        Assert.Equal(new Dictionary<string, int> { ["♂"] = 0 }, _service.VoiceVolumes);
    }

    [Fact]
    public async Task Stop_ForgetsTheSingersLevels()
    {
        var (performance, media) = CreatePerformance();
        GiveADuet(media);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        // The next thing loaded brings its own voices; a stopped console offers none.
        Assert.Empty(_service.VoiceVolumes);
    }

    private void GiveThreeTracks(Media media) =>
        _audioTracks.ReadTracksAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<AudioTrack>>(
        [
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal"),
        ]);

    [Fact]
    public async Task Seek_RebuildsTheStream_WhenTheTargetIsBehindWhereItBegan()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(200));

        // A rate change rebuilds the encode at the playhead, so the stream now starts at 200s.
        await _service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));

        await _service.SeekAsync(TimeSpan.FromSeconds(30));

        // The stream holds nothing before its own zero. Sending a bare seek would clamp to 200s
        // and the song would carry on from there, which is what a host reads as a dead scrub bar.
        Assert.True(await WaitForStreamsOpenedAsync(3));
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.FromSeconds(30), 2, 0, null, Arg.Any<CancellationToken>());
        Assert.Equal(TimeSpan.FromSeconds(30), _service.Position);
    }

    [Fact]
    public async Task Seek_SendsAPlainSeek_WhenTheTargetIsInsideTheStream()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.SeekAsync(TimeSpan.FromSeconds(90));

        // Forwards, or backwards inside a stream that began at zero, costs no ffmpeg restart.
        Assert.False(await WaitForStreamsOpenedAsync(2, attempts: 10));
        Assert.Equal(TimeSpan.FromSeconds(90), LastBroadcast<SeekCommand>()?.Position);
    }

    [Fact]
    public async Task Reopen_OpensTheReplacementBeforeClosingWhatIsPlaying()
    {
        var closedWhileOpening = new List<string>();
        var (performance, media) = CreatePerformance();

        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        // Records what had already been closed at the moment the replacement was asked for.
        _mediaStreams
            .When(m => m.OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(),
                                   Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>()))
            .Do(_ => closedWhileOpening.AddRange(
                _mediaStreams.ReceivedCalls()
                    .Where(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.CloseAsync))
                    .Select(c => (string)c.GetArguments()[0]!)));

        await _service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));

        // The screens play on from their buffer while ffmpeg spins up, and hear nothing at all if
        // the old encode was already gone.
        Assert.DoesNotContain("stream-1", closedWhileOpening);
        await _mediaStreams.Received().CloseAsync("stream-1");
    }

    [Fact]
    public async Task Reopen_KeepsTheSongPlaying_WhenTheReplacementCannotBeBuilt()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(),
                       Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns<MediaStreamSession>(_ => throw new InvalidOperationException("ffmpeg said no"));

        await _service.SetPitchAsync(2);
        await Task.Delay(200);

        // A rebuild that fails costs the host their change, not the song: the old session is still
        // open and the screens are still playing it.
        await _mediaStreams.DidNotReceive().CloseAsync("stream-1");
        Assert.Equal(PlaybackState.Playing, _service.State);
    }

    /// <summary>A rebuild resumes at the playhead it opened the stream at, and skips nothing.</summary>
    /// <remarks>The host used to skip forward by however long the rebuild took, since the room heard
    /// on from the old stream meanwhile. That lands on data ffmpeg has not written yet: the element
    /// takes over with barely a frame buffered, sounds for an instant and then starves — half a
    /// second of silence mid-song, for a sliver that would have passed unnoticed heard twice.
    /// Covering the window belongs to the transport, which knows what it is driving.</remarks>
    [Fact]
    public async Task Reopen_ResumesAtThePlayhead_AndSkipsNothing()
    {
        _display.ConnectedDeviceId.Returns("Living Room TV");

        // A rebuild held open until the test has let time pass, so any compensation would show.
        var rebuildStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rebuildMayFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdRebuild = false;
        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(),
                       Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (Volatile.Read(ref holdRebuild))
                {
                    rebuildStarted.TrySetResult();
                    await rebuildMayFinish.Task;
                }

                return new MediaStreamSession
                {
                    Id = $"stream-{Interlocked.Increment(ref _streamsOpened)}",
                    SourcePath = call.ArgAt<string>(0),
                    PlaylistUrl = $"http://host/media/stream-{_streamsOpened}/stream.m3u8",
                    StartOffset = call.ArgAt<TimeSpan>(1),
                    Pitch = call.ArgAt<int>(2),
                    Tempo = call.ArgAt<int>(3),
                };
            });

        // Held until the display reports, as a live one is: a free-running clock ticks past 60s
        // under load and says nothing about a skip.
        using var service = MakeService(TimeSpan.Zero, displayStartTimeout: TimeSpan.FromSeconds(15));

        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.SeekAsync(TimeSpan.FromSeconds(60));
        _display.ClearReceivedCalls();

        Volatile.Write(ref holdRebuild, true);
        await service.SetPitchAsync(2);
        await rebuildStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        rebuildMayFinish.SetResult();
        Assert.True(await WaitForStreamsOpenedAsync(2));
        await WaitForAsync(() => _display.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDisplayProvider.PlayAsync)));

        // Opened at the playhead, and the clock says the same: the stream's zero is where the song is.
        Assert.Equal(TimeSpan.FromSeconds(60), LastOpenedAt());
        Assert.Equal(TimeSpan.FromSeconds(60), service.Position);

        // Nothing is skipped forward on anyone's behalf. A transport that cannot cover the rebuild
        // makes the difference up inside its own load, where it knows what it is driving.
        await _display.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Seek_LandsWhereItWasAsked_NotPastIt()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(200));
        await _service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));

        await _service.SeekAsync(TimeSpan.FromSeconds(30));
        Assert.True(await WaitForStreamsOpenedAsync(3));

        // A rebuild driven by a seek must not carry the host past the place they asked for: the
        // room heard nothing there to avoid repeating.
        Assert.Equal(TimeSpan.FromSeconds(30), _service.Position);
    }

    private TimeSpan LastOpenedAt() => (TimeSpan)_mediaStreams.ReceivedCalls()
        .Last(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.OpenAsync))
        .GetArguments()[1]!;

    [Fact]
    public async Task Reopen_LeavesTheOldSessionStanding_ForConsumersStillReadingIt()
    {
        // A real grace, so the assertion is about the delay rather than the eventual close.
        using var service = MakeService(TimeSpan.Zero, retireGrace: TimeSpan.FromSeconds(30));
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));
        await Task.Delay(200);

        // Closing deletes the directory. A receiver has no second player to cross to, so it is
        // still fetching segments from the old one and would read the 404 body as media.
        await _mediaStreams.DidNotReceive().CloseAsync("stream-1");
    }

    private async Task<bool> WaitForStreamsOpenedAsync(int count, int attempts = 50)
    {
        for (var i = 0; i < attempts; i++)
        {
            if (Volatile.Read(ref _streamsOpened) >= count) return true;
            await Task.Delay(10);
        }

        return false;
    }


    // --- Stop after the last lyric -------------------------------------------------------------

    /// <summary>A minute-long song whose last sung word ends at 10s.</summary>
    private (Performance, Media) SongWhoseWordsEndAtTen() => SongWhoseWordsEndAt(10);

    /// <summary>A minute-long song whose last sung word ends at <paramref name="seconds"/>.</summary>
    private (Performance, Media) SongWhoseWordsEndAt(double seconds)
    {
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromSeconds(60);
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(WordsEndingAt(seconds));
        return (performance, media);
    }

    /// <summary>A minute's timing whose last sung word ends at <paramref name="seconds"/>.</summary>
    private static TimedLyrics WordsEndingAt(double seconds) => new()
    {
        DurationSeconds = 60,
        Bounds = new LyricBox(0, 0, 640, 360),
        Pages =
        [
            new LyricPage
            {
                ShowFromSeconds = 0,
                ShowUntilSeconds = seconds + 1,
                Lines = [new LyricLine { Syllables = [new(2, 6, "la"), new(6, seconds, "la")] }],
            },
        ],
    };

    /// <param name="settle">Waits for the stop the tick may have started; false when that stop
    /// fades, since its fade waits on this test's clock and would never finish.</param>
    private async Task PlayToAsync(PlaybackService service, TimeSpan position, bool settle = true)
    {
        _clock.Advance(position - service.Position);
        await service.TickAsync();
        if (settle) await ConclusionsAsync();
    }

    [Fact]
    public async Task OutroStop_StopsTheSong_TheSetSecondsAfterTheLastWord()
    {
        var service = MakeService(TimeSpan.Zero, outroStopSeconds: 3);
        var (performance, media) = SongWhoseWordsEndAtTen();
        var ended = 0;
        service.PerformanceEnded += (_, _) => ended++;

        await service.LoadAsync(performance, media);
        await service.PlayAsync();

        await PlayToAsync(service, TimeSpan.FromSeconds(12.9));
        Assert.Equal(PlaybackState.Playing, service.State);

        await PlayToAsync(service, TimeSpan.FromSeconds(13));

        // The ordinary stop: the turn ends as though the song had run out.
        Assert.Equal(PlaybackState.Stopped, service.State);
        Assert.Null(service.CurrentPerformance);
        Assert.Equal(1, ended);
    }

    [Fact]
    public async Task OutroStop_FadesOverTheStopFade()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(400), outroStopSeconds: 2);
        var (performance, media) = SongWhoseWordsEndAtTen();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(12), settle: false);

        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
        Assert.Equal(TimeSpan.FromMilliseconds(400), service.StopFadeDuration);
    }

    [Fact]
    public async Task OutroStop_Off_LetsTheOutroRunOn()
    {
        var service = MakeService(TimeSpan.Zero);
        var (performance, media) = SongWhoseWordsEndAtTen();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(30));

        Assert.Equal(PlaybackState.Playing, service.State);
    }

    /// <summary>Ticks until the words read off the tick have landed and the stop they allow has run.</summary>
    private async Task TickUntilStoppedAsync(PlaybackService service)
    {
        for (var i = 0; i < 100 && service.State != PlaybackState.Stopped; i++)
        {
            await service.TickAsync();
            await ConclusionsAsync();
            if (service.State != PlaybackState.Stopped) await Task.Delay(10);
        }
    }

    /// <summary>The dashboard toggle switched on mid-song: that song's outro is cut short too, its
    /// words read then rather than at load.</summary>
    [Fact]
    public async Task OutroStop_SwitchedOnMidSong_StopsThatSong()
    {
        var service = MakeService(TimeSpan.Zero);
        var (performance, media) = SongWhoseWordsEndAtTen();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(5));
        var readsBefore = _timedLyrics.ReceivedCalls().Count();

        await VenueOutroStopAsync(3);
        await PlayToAsync(service, TimeSpan.FromSeconds(6));
        await WaitUntilAsync(() => _timedLyrics.ReceivedCalls().Count() > readsBefore);
        await service.LastWordReading.WaitAsync(TimeSpan.FromSeconds(5));

        await PlayToAsync(service, TimeSpan.FromSeconds(12.9));
        Assert.Equal(PlaybackState.Playing, service.State);
        await PlayToAsync(service, TimeSpan.FromSeconds(13));
        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    /// <summary>Switched off, the lyrics offset moved while off, then switched back on: the words are
    /// read again, so the stop goes by where the room now sees the last word, not where it was.</summary>
    [Fact]
    public async Task OutroStop_OffThenOffsetMovedThenOnAgain_GoesByTheNewLastWord()
    {
        var service = MakeService(TimeSpan.Zero, outroStopSeconds: 3);
        var (performance, media) = SongWhoseWordsEndAtTen();
        await service.LoadAsync(performance, media).WaitAsync(TimeSpan.FromSeconds(5));
        await service.PlayAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await PlayToAsync(service, TimeSpan.FromSeconds(5)).WaitAsync(TimeSpan.FromSeconds(5));

        await VenueOutroStopAsync(0);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(WordsEndingAt(12));
        await _broker.PublishAsync(new TimedLyricsSettingsChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        await VenueOutroStopAsync(3);
        await PlayToAsync(service, TimeSpan.FromSeconds(6)).WaitAsync(TimeSpan.FromSeconds(5));
        await service.LastWordReading.WaitAsync(TimeSpan.FromSeconds(5));

        // The words now end at 12 s, so the stop belongs at 15 s, not at the old 13 s.
        await PlayToAsync(service, TimeSpan.FromSeconds(14.9)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackState.Playing, service.State);
        await PlayToAsync(service, TimeSpan.FromSeconds(15)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    /// <summary>Switched on after the stop point has passed: the song stops now, with the stop fade.</summary>
    [Fact]
    public async Task OutroStop_SwitchedOnPastTheStopPoint_StopsNow()
    {
        var service = MakeService(TimeSpan.Zero);
        var (performance, media) = SongWhoseWordsEndAtTen();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(30));

        await VenueOutroStopAsync(3);
        await TickUntilStoppedAsync(service);

        Assert.Equal(PlaybackState.Stopped, service.State);
    }

    /// <summary>Switched off mid-song, before the stop point: the outro runs on.</summary>
    [Fact]
    public async Task OutroStop_SwitchedOffMidSong_LetsTheOutroRunOn()
    {
        var service = MakeService(TimeSpan.Zero, outroStopSeconds: 3);
        var (performance, media) = SongWhoseWordsEndAtTen();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(11));

        await VenueOutroStopAsync(0);
        await PlayToAsync(service, TimeSpan.FromSeconds(30));

        Assert.Equal(PlaybackState.Playing, service.State);
    }

    /// <summary>An ad isn't a singer's song: switching it on during one reads nothing and stops nothing.</summary>
    [Fact]
    public async Task OutroStop_SwitchedOnDuringAnAd_ReadsNoWords()
    {
        var service = MakeService(TimeSpan.Zero);
        await service.PlayAdAsync(new AdPlayback { Visual = CreateAd(), Duration = TimeSpan.FromSeconds(30) });
        var readsBefore = _timedLyrics.ReceivedCalls().Count();

        await VenueOutroStopAsync(3);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await service.TickAsync();
        await Task.Delay(50);

        Assert.Equal(readsBefore, _timedLyrics.ReceivedCalls().Count());
    }

    [Fact]
    public async Task OutroStop_ASongWithNoTimedWords_PlaysToTheEnd()
    {
        var service = MakeService(TimeSpan.Zero, outroStopSeconds: 1);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromSeconds(60);

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(30));

        Assert.Equal(PlaybackState.Playing, service.State);
    }

    [Fact]
    public async Task OutroStop_PlayDuringTheFade_KeepsTheSong_UntilASeekBackBeforeTheStopPoint()
    {
        var service = MakeService(TimeSpan.FromMilliseconds(400), outroStopSeconds: 2);
        var (performance, media) = SongWhoseWordsEndAtTen();

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(12), settle: false);
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);

        // The host wants the outro after all.
        await service.PlayAsync();
        await PlayToAsync(service, service.Position + TimeSpan.FromSeconds(5), settle: false);
        Assert.Equal(PlaybackState.Playing, service.State);

        // Back into the words, the outro earns its stop again.
        await service.SeekAsync(TimeSpan.FromSeconds(8));
        await service.PlayAsync();
        await PlayToAsync(service, TimeSpan.FromSeconds(12), settle: false);
        await WaitUntilAsync(() => service.State == PlaybackState.Stopping);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);

        Assert.True(condition());
    }

    private static (Performance, Media) CreatePerformance()
    {
        var singerId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        var performance = new Performance
        {
            Id = Guid.NewGuid(),
            SingerId = singerId,
            MediaId = mediaId,
            CreatedDate = DateTime.Now,
            QueuePosition = 1
        };
        var media = new Media { Id = mediaId, FilePath = "/music/media.mp4", Title = "Media", Status = MediaStatus.Ready };
        return (performance, media);
    }

    /// <summary>The venue decides whether a queued name that differs from the singer's is shown.</summary>
    [Theory]
    [InlineData(true, "DJ P")]
    [InlineData(false, "Priya")]
    public async Task LoadAsync_ANameQueuedWithTheSong_IsHonouredOnlyIfTheVenueAllowsIt(bool allowAliases, string expected)
    {
        var (performance, media) = CreatePerformance();
        performance.SungAs = "DJ P";
        ArrangeSinger(performance.SingerId, "Priya");
        ArrangeVenue(allowAliases);

        await _service.LoadAsync(performance, media);

        Assert.Equal(expected, _service.CurrentSingerName);
    }

    /// <summary>The screen's intro card names the singer by the same rule the console does.</summary>
    [Theory]
    [InlineData(true, "DJ P")]
    [InlineData(false, "Priya")]
    public async Task LoadAsync_ASongWithWords_NamesTheSingerOnTheIntroCardByTheVenuesAliasRule(bool allowAliases, string expected)
    {
        var (performance, media) = CreatePerformance();
        performance.SungAs = "DJ P";
        ArrangeSinger(performance.SingerId, "Priya");
        ArrangeVenue(allowAliases);
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(new TimedLyrics
        {
            DurationSeconds = 90,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages = [new LyricPage { ShowFromSeconds = 12, ShowUntilSeconds = 16 }],
        });

        await _service.LoadAsync(performance, media);

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<SetTimedLyricsCommand>(command => command.Intro != null && command.Intro.Singer == expected));
    }

    [Fact]
    public async Task LoadAsync_NoNameQueuedWithTheSong_NamesTheSinger()
    {
        var (performance, media) = CreatePerformance();
        ArrangeSinger(performance.SingerId, "Priya");
        ArrangeVenue(allowAliases: true);

        await _service.LoadAsync(performance, media);

        Assert.Equal("Priya", _service.CurrentSingerName);
    }

    [Fact]
    public async Task LoadAsync_TheSingerIsGoneButTheNameWasRecorded_StillNamesThem()
    {
        // Why the name is kept on the row at all: a performance outlives the singer it points at.
        var (performance, media) = CreatePerformance();
        performance.SungAs = "DJ P";
        _queueService.Users.Returns([]);
        ArrangeVenue(allowAliases: false);

        await _service.LoadAsync(performance, media);

        Assert.Equal("DJ P", _service.CurrentSingerName);
    }

    [Fact]
    public async Task StoppingPlayback_TakesTheNameDownWithTheSong()
    {
        var (performance, media) = CreatePerformance();
        performance.SungAs = "DJ P";
        ArrangeSinger(performance.SingerId, "Priya");
        ArrangeVenue(allowAliases: true);
        await _service.LoadAsync(performance, media);

        await _service.StopAsync();

        Assert.Null(_service.CurrentSingerName);
    }

    private void ArrangeSinger(Guid id, string name)
        => _queueService.Users.Returns([new KHostUser { Id = id, Name = name }]);

    private void VenueCrossfades(bool on) => _venue!.Settings.CrossfadeIntoBreakMusic = on;

    /// <summary>The venue's "Stop after the last lyric" changed mid-song (Edit Venue or the bar's
    /// toggle): saved, then announced, as a save is.</summary>
    private async Task VenueOutroStopAsync(int seconds)
    {
        _venue!.Settings.OutroStopSeconds = seconds;
        _broker.Announce(new SelectedVenueChanged());
        await Task.Delay(20);
    }

    private void ArrangeVenue(bool allowAliases) => _venue!.Settings.AllowAliases = allowAliases;

    // --- the lyric adjustments changing mid-song ---

    private static TimedLyrics WordsOnAPage() => new()
    {
        DurationSeconds = 90,
        Bounds = new LyricBox(0, 0, 640, 360),
        Pages = [new LyricPage { ShowFromSeconds = 1, ShowUntilSeconds = 5 }],
    };

    /// <summary>A television that wants the words in the picture, and nothing else connected.</summary>
    private void ConnectABurningDisplay(bool burnsLyrics)
    {
        ConnectScreens(0);
        _display.ConnectedDeviceId.Returns("Living Room TV");
        _display.DescribeTarget().Returns(new RenderTarget { BurnLyrics = burnsLyrics });
    }

    [Fact]
    public async Task LyricSettingsChanged_ABurningDisplayPlayingWords_RebuildsTheStreamAtThePlayhead()
    {
        ConnectABurningDisplay(burnsLyrics: true);
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(WordsOnAPage());
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(45));

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        // The same rebuild a key change makes: a new encode opened where the song is, handed over.
        Assert.True(await WaitForStreamsOpenedAsync(2));
        Assert.True(await WaitForDisplayLoadsAsync(2));
        await _mediaStreams.Received(1).OpenAsync(
            media.FilePath, TimeSpan.FromSeconds(45), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LyricSettingsChanged_ADisplayThatDrawsItsOwnWords_DoesNotRebuild()
    {
        ConnectABurningDisplay(burnsLyrics: false);
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(WordsOnAPage());
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        // Its encode carries no words, so a rebuild would be a hole in the song for nothing.
        Assert.False(await WaitForStreamsOpenedAsync(2, attempts: 30));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LyricSettingsChanged_ASongWithNoWordsToBurn_DoesNotRebuild(bool pagesButEmpty)
    {
        ConnectABurningDisplay(burnsLyrics: true);
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>())
            .Returns(pagesButEmpty ? WordsOnAPage() with { Pages = [] } : null);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        Assert.False(await WaitForStreamsOpenedAsync(2, attempts: 30));
    }

    [Fact]
    public async Task LyricSettingsChanged_NothingLoaded_DoesNotRebuild()
    {
        ConnectABurningDisplay(burnsLyrics: true);
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(WordsOnAPage());

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        Assert.False(await WaitForStreamsOpenedAsync(1, attempts: 30));
    }

    [Fact]
    public async Task LyricSettingsChanged_ASongWithWordsOnTheScreen_ResendsThemReadAgain_AsAReplacement()
    {
        var (performance, media) = CreatePerformance();
        var first = WordsOnAPage();
        var adjusted = WordsOnAPage();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(first, adjusted);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        await _screenServer.Received(1).BroadcastCommandAsync(
            Arg.Is<SetTimedLyricsCommand>(command => command.Replacing && ReferenceEquals(command.Lyrics, adjusted)));

        // Words swapped in under the song: no reload, no restart, no new encode.
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<LoadMediaCommand>());
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<PlayCommand>());
        Assert.Equal(1, Volatile.Read(ref _streamsOpened));
    }

    [Fact]
    public async Task LyricSettingsChanged_ASongWithNoWords_SendsTheScreenNothing()
    {
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _screenServer.ClearReceivedCalls();

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        // An adjustment works on words, so a song with none still has none to send.
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<SetTimedLyricsCommand>());
    }

    [Fact]
    public async Task LyricSettingsChanged_TheScreenHasGone_ReadsNoWordsForIt()
    {
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(WordsOnAPage());
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        ConnectScreens(0);

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        // A screen that comes back gets the words whole with its replay; nothing is owed now.
        await _timedLyrics.Received(1).GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>());
    }

    /// <summary>Between a song's program moving and its words being read, the screen still holds
    /// the last song's; a replacement then would light the new words over the old song.</summary>
    [Fact]
    public async Task LyricSettingsChanged_WhileTheNextSongIsStillLoading_SendsTheScreenNothing()
    {
        var (first, firstMedia) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(WordsOnAPage());
        await _service.LoadAsync(first, firstMedia);
        await _service.PlayAsync();

        var probing = new TaskCompletionSource<IReadOnlyList<AudioTrack>>();
        _audioTracks.ReadTracksAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(probing.Task);
        var (next, nextMedia) = CreatePerformance();
        var loading = _service.LoadAsync(next, nextMedia);
        _screenServer.ClearReceivedCalls();

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Is<SetTimedLyricsCommand>(command => command.Replacing));

        probing.SetResult([]);
        await loading;
    }

    [Fact]
    public async Task LyricSettingsChanged_AfterTheSongEnded_SendsTheScreenNothing()
    {
        var (performance, media) = CreatePerformance();
        _timedLyrics.GetTimedLyricsAsync(media.FilePath, Arg.Any<CancellationToken>()).Returns(WordsOnAPage());
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.StopAsync();
        _screenServer.ClearReceivedCalls();

        await _broker.PublishAsync(new TimedLyricsSettingsChanged());

        // Words sent now would light over the venue's card.
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<SetTimedLyricsCommand>());
    }

    // --- a display report racing a pause, and a load racing a stream rebuild ---

    private volatile bool _receiverConnected;
    private readonly ThreadLocal<bool> _onHeldReportThread = new();

    /// <summary>Starts a receiver report that has passed the transport-state check but not yet
    /// moved the playhead, and holds it there until released.</summary>
    /// <remarks>The hold is inside the carrying-display lookup, which runs between the two.</remarks>
    private async Task<(Task Landed, Action Release)> ReceiverReportHeldInFlightAsync(TimeSpan position, DateTime sampledAtUtc)
    {
        var inWindow = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();

        _display.ConnectedDeviceId.Returns(_ =>
        {
            if (!_onHeldReportThread.Value) return _receiverConnected ? "Living Room TV" : null;

            inWindow.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return "Living Room TV";
        });

        var landed = Task.Factory.StartNew(() =>
        {
            _onHeldReportThread.Value = true;
            _display.PlaybackStatusChanged += Raise.Event<EventHandler<DisplayPlaybackStatus>>(_display,
                new DisplayPlaybackStatus { Position = position, IsPlaying = true, SampledAtUtc = sampledAtUtc });
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.True(await Task.Run(() => inWindow.Wait(TimeSpan.FromSeconds(5))), "the report never reached the window");

        return (landed, release.Set);
    }

    private async Task PlayingOnAReceiverAsync(TimeSpan playedFor)
    {
        ConnectScreens(0);
        _receiverConnected = true;
        _display.ConnectedDeviceId.Returns("Living Room TV");

        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        _clock.Advance(playedFor);
        await _service.TickAsync();
    }

    [Fact]
    public async Task Pause_AReportSampledBeforeItLandingAfter_LeavesThePlayheadWherePaused()
    {
        await PlayingOnAReceiverAsync(TimeSpan.FromSeconds(2));
        var (landed, release) = await ReceiverReportHeldInFlightAsync(TimeSpan.FromSeconds(30), Now - TimeSpan.FromSeconds(1));

        try
        {
            await _service.PauseAsync();
        }
        finally
        {
            release();
        }

        var paused = _service.Position;
        await landed;

        Assert.Equal(paused, _service.Position);
    }

    [Fact]
    public async Task DisplayLoss_AReportSampledBeforeTheParkLandingAfter_LeavesTheSongAtTheStart()
    {
        await PlayingOnAReceiverAsync(TimeSpan.FromSeconds(2));
        var (landed, release) = await ReceiverReportHeldInFlightAsync(TimeSpan.FromSeconds(30), Now - TimeSpan.FromSeconds(1));

        try
        {
            _receiverConnected = false;
            _broker.Announce(new DisplaysChanged());

            Assert.True(await WaitForParkedAtStartAsync());
        }
        finally
        {
            release();
        }

        await landed;

        Assert.Equal(TimeSpan.Zero, _service.Position);
    }

    private readonly List<MediaStreamSession> _sessions = [];

    private MediaStreamSession OpenSession(NSubstitute.Core.CallInfo call)
    {
        var n = Interlocked.Increment(ref _streamsOpened);
        var session = new MediaStreamSession
        {
            Id = $"stream-{n}",
            SourcePath = call.ArgAt<string>(0),
            PlaylistUrl = $"http://host/media/stream-{n}/stream.m3u8",
            StartOffset = call.ArgAt<TimeSpan>(1),
            Pitch = call.ArgAt<int>(2),
            Tempo = call.ArgAt<int>(3),
        };
        lock (_sessions) _sessions.Add(session);
        return session;
    }

    /// <summary>Holds the first stream opened at <paramref name="pitch"/> until released.</summary>
    private (Task Building, TaskCompletionSource Release) HoldTheStreamOpenedAtPitch(int pitch)
    {
        var building = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = 0;

        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (call.ArgAt<int>(2) == pitch && Interlocked.Exchange(ref held, 1) == 0)
                {
                    building.TrySetResult();
                    await release.Task;
                }

                return OpenSession(call);
            });

        return (building.Task, release);
    }

    private int LoadsSent() => Broadcasts().OfType<LoadMediaCommand>().Count();

    private static (Performance, Media) CreateNextPerformance()
    {
        var (performance, media) = CreatePerformance();
        media.FilePath = "/music/next.mp4";
        return (performance, media);
    }

    [Fact]
    public async Task AReopenStillBuilding_WhenTheNextSongLoads_LeavesTheNextSongOnTheDisplay()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        var (building, release) = HoldTheStreamOpenedAtPitch(2);

        await _service.SetPitchAsync(2);
        await building.WaitAsync(TimeSpan.FromSeconds(5));

        var (next, nextMedia) = CreateNextPerformance();
        var loading = _service.LoadAsync(next, nextMedia);
        release.SetResult();
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => LoadsSent() >= 3);

        MediaStreamSession nextSession;
        lock (_sessions) nextSession = Assert.Single(_sessions, s => s.SourcePath == nextMedia.FilePath);
        Assert.Equal(nextSession.PlaylistUrl, LastBroadcast<LoadMediaCommand>()?.StreamUrl);
        await _mediaStreams.DidNotReceive().CloseAsync(nextSession.Id);

        await _service.StopAsync();

        // Only what the song holds is closed at its end: this proves the next song's encode is it.
        await _mediaStreams.Received(1).CloseAsync(nextSession.Id);
    }

    [Fact]
    public async Task AReopenQueuedForTheLastSong_DoesNotRebuildTheNextOne()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(45));
        await _service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));
        var (building, release) = HoldTheStreamOpenedAtPitch(3);

        await _service.SetPitchAsync(3);
        await building.WaitAsync(TimeSpan.FromSeconds(5));

        // Behind the stream, so it asks for a rebuild of its own, queued behind the one building.
        var seeking = _service.SeekAsync(TimeSpan.FromSeconds(10));
        var (next, nextMedia) = CreateNextPerformance();
        var loading = _service.LoadAsync(next, nextMedia);
        release.SetResult();
        await Task.WhenAll(seeking, loading).WaitAsync(TimeSpan.FromSeconds(5));

        lock (_sessions)
            Assert.Single(_sessions, s => s.SourcePath == nextMedia.FilePath);
    }

    [Fact]
    public async Task AnAdStartedWhileAReopenIsStillBuilding_IsWhatTheDisplayEndsOn()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        var (building, release) = HoldTheStreamOpenedAtPitch(2);

        await _service.SetPitchAsync(2);
        await building.WaitAsync(TimeSpan.FromSeconds(5));
        await _service.StopAsync();

        var ad = CreateAd();
        var playing = _service.PlayAdAsync(ad);
        release.SetResult();
        Assert.True(await playing.WaitAsync(TimeSpan.FromSeconds(5)));
        await WaitForAsync(() => LoadsSent() >= 3);

        MediaStreamSession adSession;
        lock (_sessions) adSession = Assert.Single(_sessions, s => s.SourcePath == ad.FilePath);
        Assert.Equal(adSession.PlaylistUrl, LastBroadcast<LoadMediaCommand>()?.StreamUrl);
    }

    private List<string> ClosedSessions() => [.. _mediaStreams.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.CloseAsync))
        .Select(c => (string)c.GetArguments()[0]!)];

    /// <summary>Starts a key change whose rebuild is held mid-build, then stops the song under it.</summary>
    private async Task<MediaStreamSession> StopWhileAReopenIsBuildingAsync()
    {
        var (performance, media) = CreatePerformance();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        var (building, release) = HoldTheStreamOpenedAtPitch(2);

        await _service.SetPitchAsync(2);
        await building.WaitAsync(TimeSpan.FromSeconds(5));

        var stopping = _service.StopAsync();
        release.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        MediaStreamSession? rebuilt = null;
        await WaitForAsync(() =>
        {
            lock (_sessions) rebuilt = _sessions.FirstOrDefault(s => s.Pitch == 2);
            return rebuilt is not null && ClosedSessions().Contains(rebuilt.Id);
        });

        return Assert.IsType<MediaStreamSession>(rebuilt);
    }

    [Fact]
    public async Task AReopenStillBuilding_WhenTheSongStops_ClosesItsEncodeAndLeavesTheDisplayAlone()
    {
        var loadsBefore = 0;
        _screenServer.When(s => s.BroadcastCommandAsync(Arg.Any<StopCommand>())).Do(_ => loadsBefore = LoadsSent());

        var rebuilt = await StopWhileAReopenIsBuildingAsync();
        await Task.Delay(50);

        Assert.Equal(loadsBefore, LoadsSent());
        Assert.Single(ClosedSessions(), id => id == rebuilt.Id);
    }

    [Fact]
    public async Task AStopDuringAReopen_ClosesEveryEncodeOnce()
    {
        await StopWhileAReopenIsBuildingAsync();
        await Task.Delay(50);

        var closed = ClosedSessions();
        Assert.Equal(closed.Distinct().Count(), closed.Count);
        Assert.Contains("stream-1", closed);
    }

    [Fact]
    public async Task APlayCancellingAFadingStop_WaitsForAReopenInsteadOfOpeningASecondStream()
    {
        using var service = MakeService(TimeSpan.FromSeconds(5));
        var (performance, media) = CreatePerformance();
        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.SeekAsync(TimeSpan.FromSeconds(45));
        await service.SetPitchAsync(2);
        Assert.True(await WaitForStreamsOpenedAsync(2));
        var (building, release) = HoldTheStreamOpenedAtPitch(2);

        // Behind the rebuilt stream, so this reopens at 10s and moves the playhead there first.
        var seeking = service.SeekAsync(TimeSpan.FromSeconds(10));
        await building.WaitAsync(TimeSpan.FromSeconds(5));
        var stopping = service.StopAsync();
        var playing = service.PlayAsync();
        release.SetResult();
        await Task.WhenAll(seeking, playing).WaitAsync(TimeSpan.FromSeconds(5));
        _clock.Advance(TimeSpan.FromSeconds(5));
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        lock (_sessions)
            Assert.Single(_sessions, s => s.StartOffset == TimeSpan.FromSeconds(10));
        Assert.Equal(PlaybackState.Playing, service.State);
    }

    [Fact]
    public async Task EveryPathThatRebuildsOrParks_StillLetsTheNextSongAndAnAdLoad()
    {
        var work = Task.Run(async () =>
        {
            var (performance, media) = CreatePerformance();
            await _service.LoadAsync(performance, media);
            await _service.PlayAsync();
            await _service.SeekAsync(TimeSpan.FromSeconds(45));

            // Reopen, display loss and rejoin replay each hold the reload lock while they work.
            await _service.SetPitchAsync(2);
            Assert.True(await WaitForStreamsOpenedAsync(2));
            ConnectScreens(0);
            Assert.True(await WaitForParkedAtStartAsync());
            ConnectScreens(1);
            Assert.True(await WaitForStreamsOpenedAsync(3));

            var (next, nextMedia) = CreateNextPerformance();
            await _service.LoadAsync(next, nextMedia);
            await _service.PlayAsync();
            await _service.StopAsync();

            Assert.True(await _service.PlayAdAsync(CreateAd()));
        });

        Assert.Same(work, await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(5))));
        await work;
    }

    // --- the short version (Beta: short mode) ---

    /// <summary>A 100 s song starting at 10 s and jumping 40 → 60: 70 s long.</summary>
    private static readonly ShortPlan ShortPlanFor100 = new()
    {
        RulesVersion = 1,
        AudioHash = "x",
        DurationSeconds = 100,
        Intro = new ShortIntro(10),
        Cuts = [new ShortCut(40, 60, 0.9, 0)],
    };

    /// <summary>Stems at the written key, as KaraFun answers; a stream once transposed.</summary>
    private (Performance Performance, Media Media) ShortTurn(bool marked = true, ShortPlan? plan = null, int pitch = 0)
    {
        _renderer.Answer = request => request.Pitch == 0 && request.Tempo == 0
            ? new MediaRendition { Stems = [new StemSource(0, AudioTrackRole.Music, "http://host/media/stems/stem0.ogg", AudioMix.MaxVolume)], SeekableInPlace = true }
            : new MediaRendition { Url = "http://host/media/cut/stream.m3u8", StartOffset = request.StartOffset };

        var (performance, media) = CreatePerformance();
        performance.Short = marked;
        performance.Pitch = pitch;
        media.Duration = TimeSpan.FromSeconds(100);

        _shortPlans.Enabled.Returns(true);
        _shortPlans.Read(media.Id).Returns(plan ?? ShortPlanFor100);
        _shortPlans.ReadForAsync(media, Arg.Any<IReadOnlyList<StemSource>>(), Arg.Any<CancellationToken>()).Returns(plan ?? ShortPlanFor100);
        return (performance, media);
    }

    [Fact]
    public async Task Load_AShortTurn_SendsTheScreenItsPieces()
    {
        var (performance, media) = ShortTurn();

        await _service.LoadAsync(performance, media);

        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>(load =>
            load.ShortPieces is [{ From: 10, To: 40 }, { From: 60, To: 100 }]));
        Assert.Equal(70, _shortPlayback.TimelineFor(media.Id)!.Length, 6);
    }

    [Fact]
    public async Task Load_ATurnNotMarkedShort_PlaysInFull()
    {
        var (performance, media) = ShortTurn(marked: false);

        await _service.LoadAsync(performance, media);

        Assert.True(await WaitForBroadcastAsync<LoadMediaCommand>(load => load.ShortPieces is null));
        Assert.Null(_shortPlayback.TimelineFor(media.Id));
    }

    [Fact]
    public async Task Load_ShortModeOff_PlaysInFull()
    {
        var (performance, media) = ShortTurn();
        _shortPlans.Enabled.Returns(false);

        await _service.LoadAsync(performance, media);

        Assert.Null(_shortPlayback.TimelineFor(media.Id));
    }

    /// <summary>Not worked out yet: the song plays in full, the host is told, and it is worked out
    /// for the next time.</summary>
    [Fact]
    public async Task Load_AShortTurnWithNoPlanYet_PlaysInFullAndSaysSo()
    {
        var (performance, media) = ShortTurn();
        _shortPlans.Read(media.Id).Returns((ShortPlan?)null);
        _shortPlans.ReadForAsync(media, Arg.Any<IReadOnlyList<StemSource>>(), Arg.Any<CancellationToken>()).Returns((ShortPlan?)null);

        await _service.LoadAsync(performance, media);

        Assert.Null(_shortPlayback.TimelineFor(media.Id));
        _flash.Received(1).Show(Arg.Is<string>(s => s.Contains("in full")), FlashType.Warning);
        _shortPlans.Received(1).Request(media);
    }

    /// <summary>A song fetched again with another backing track: the kept cuts would land in the
    /// wrong places, so it plays in full and is worked out again.</summary>
    [Fact]
    public async Task Load_AShortTurnWhosePlanIsForAnotherBackingTrack_PlaysInFullAndAsksForANewOne()
    {
        var (performance, media) = ShortTurn();
        _shortPlans.ReadForAsync(media, Arg.Any<IReadOnlyList<StemSource>>(), Arg.Any<CancellationToken>()).Returns((ShortPlan?)null);

        await _service.LoadAsync(performance, media);

        Assert.Null(_shortPlayback.TimelineFor(media.Id));
        _shortPlans.Received(1).Request(media);
        await _shortPlans.Received(1).ReadForAsync(media,
            Arg.Is<IReadOnlyList<StemSource>>(stems => stems.Any(stem => stem.Url == "http://host/media/stems/stem0.ogg")), Arg.Any<CancellationToken>());
    }

    /// <summary>The page plays stems only at the written key; anything else is a stream it cannot jump in.</summary>
    [Fact]
    public async Task Load_AShortTurnInAnotherKey_PlaysInFullAndSaysSo()
    {
        var (performance, media) = ShortTurn(pitch: 2);

        await _service.LoadAsync(performance, media);

        Assert.Null(_shortPlayback.TimelineFor(media.Id));
        _flash.Received(1).Show(Arg.Is<string>(s => s.Contains("in full")), FlashType.Warning);
    }

    /// <summary>Let play out, the page's own end report ends it.</summary>
    [Fact]
    public async Task AShortSong_EndReportedAfterTheSettle_Concludes()
    {
        var (performance, media) = ShortTurn();          // 100 s song, short version 70 s
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(1300));
        await _service.SeekAsync(TimeSpan.FromSeconds(90));   // clamped to 70

        RaiseScreenEnded(sampledAfterNow: TimeSpan.FromSeconds(2));
        await ConclusionsAsync();

        Assert.Null(_service.CurrentPerformance);
    }

    /// <summary>Dragged to its very end, the page's one end report falls inside the settle and is
    /// dropped: the clock ends it at the short length, not the full song's.</summary>
    [Fact]
    public async Task AShortSong_SeekedToItsEnd_TheClockEndsItAtTheShortLength()
    {
        var (performance, media) = ShortTurn();          // 100 s song, short version 70 s
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(1300));

        await _service.SeekAsync(TimeSpan.FromSeconds(90));   // clamped to 70, the short end
        RaiseScreenEnded(sampledAfterNow: TimeSpan.FromMilliseconds(250));   // next 250 ms report
        Assert.Equal(0, ConclusionsDeferred());              // dropped by EndedSettle

        _clock.Advance(TimeSpan.FromSeconds(2));
        await _service.TickAsync();
        for (var i = 0; i < 50 && _service.CurrentPerformance is not null; i++) await Task.Delay(10);

        Assert.Null(_service.CurrentPerformance);
    }

    [Fact]
    public async Task Seek_AShortSong_StopsAtTheEndOfTheShortVersion()
    {
        var (performance, media) = ShortTurn();
        await _service.LoadAsync(performance, media);

        await _service.SeekAsync(TimeSpan.FromSeconds(90));

        Assert.True(await WaitForBroadcastAsync<SeekCommand>(seek => seek.Position == TimeSpan.FromSeconds(70)));
    }

    /// <summary>Key and tempo would hand the song to a stream with no cuts in it.</summary>
    [Fact]
    public async Task SetPitch_OnAShortSong_IsRefused()
    {
        var (performance, media) = ShortTurn();
        await _service.LoadAsync(performance, media);
        _screenServer.ClearReceivedCalls();

        await _service.SetPitchAsync(1);
        await Task.Delay(50);

        Assert.Equal(0, _service.Pitch);
        Assert.Null(LastBroadcast<LoadMediaCommand>());
        _flash.Received(1).Show(Arg.Is<string>(s => s.Contains("short version")), FlashType.Warning);
    }

    /// <summary>A cut switched mid-song: the same moment of the song, at its new short time.</summary>
    [Fact]
    public async Task ShortPlansChanged_ForTheSongPlaying_MovesThePlayheadWithTheTimeline()
    {
        var (performance, media) = ShortTurn();
        await _service.LoadAsync(performance, media);
        await _service.SeekAsync(TimeSpan.FromSeconds(5));          // song 15

        _shortPlans.Read(media.Id).Returns(ShortPlanFor100 with { Intro = new ShortIntro(10, On: false) });
        _broker.Announce(new ShortPlansChanged(media.Id));

        Assert.Equal(15, _service.Position.TotalSeconds, 3);
        Assert.Equal(80, _shortPlayback.TimelineFor(media.Id)!.Length, 6);
    }

    [Fact]
    public async Task ShortPlansChanged_ForAnotherSong_ChangesNothing()
    {
        var (performance, media) = ShortTurn();
        await _service.LoadAsync(performance, media);
        var timeline = _shortPlayback.TimelineFor(media.Id);

        _broker.Announce(new ShortPlansChanged(Guid.NewGuid()));

        Assert.Same(timeline, _shortPlayback.TimelineFor(media.Id));
    }

    [Fact]
    public async Task Stop_AShortSong_ClearsItsTimeline()
    {
        var (performance, media) = ShortTurn();
        await _service.LoadAsync(performance, media);
        await _service.PlayAsync();

        await _service.StopAsync();

        Assert.Null(_shortPlayback.TimelineFor(media.Id));
    }

    /// <summary>A song runs out and, while its stream is being closed, the host loads the next singer's
    /// song. That song's slot was locked by its load and stays locked: the old song's end unlocks the
    /// slot before it waits on the close, never after, when the slot is already the next singer's.</summary>
    [Fact]
    public async Task SongEnd_NextLoadedWhileItsStreamCloses_SlotStaysLocked()
    {
        var (first, _) = await PlayingAsync(TimeSpan.FromSeconds(10));
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaStreams.CloseAsync("stream-1").Returns(_ => closing.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => _mediaStreams.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.CloseAsync)));

        var (next, nextMedia) = CreatePerformance();
        await _service.LoadAsync(next, nextMedia).WaitAsync(TimeSpan.FromSeconds(5));
        _queueService.Received().LockTopSlot();
        _queueService.ClearReceivedCalls();

        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        closing.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(next, _service.CurrentPerformance);
        await _performanceService.Received(1).DequeueAsync(first.SingerId, first.Id);
        _queueService.DidNotReceive().UnlockTopSlot();
    }

    /// <summary>A video ad runs out and, while its encode is being closed, a second ad with its own
    /// sound starts. The first ad's end leaves break music down: the second ad put it down for itself,
    /// and brought back now it would play under (or replace) the second ad's voiceover.</summary>
    [Fact]
    public async Task AdEnd_AnAdWithSoundStartedWhileItsStreamCloses_BedStaysDown()
    {
        Assert.True(await _service.PlayAdAsync(CreateAd(TimeSpan.FromSeconds(10))));
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaStreams.CloseAsync("stream-1").Returns(_ => closing.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => _mediaStreams.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.CloseAsync)));

        _breakMusic.ClearReceivedCalls();
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(12) }));

        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        closing.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(_service.IsPlayingAd);
        await _breakMusic.DidNotReceive().RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>The control: the same slow close with nothing started meanwhile brings the bed back,
    /// once, when the close is done.</summary>
    [Fact]
    public async Task AdEnd_NothingStartedWhileItsStreamCloses_BedComesBackOnce()
    {
        Assert.True(await _service.PlayAdAsync(CreateAd(TimeSpan.FromSeconds(10))));
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaStreams.CloseAsync("stream-1").Returns(_ => closing.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => _mediaStreams.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.CloseAsync)));
        _breakMusic.ClearReceivedCalls();

        // The clock's own timer may be the one running the end, so its last word is waited for.
        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        closing.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(_service.IsPlayingAd);
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>A silent still started in the same window takes nothing from the bed, so the first
    /// ad's end still brings it back, once, and the still runs over it.</summary>
    [Fact]
    public async Task AdEnd_ASilentStillStartedWhileItsStreamCloses_BedComesBackUnderIt()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns("http://host/media/image/x");
        Assert.True(await _service.PlayAdAsync(CreateAd(TimeSpan.FromSeconds(10))));
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaStreams.CloseAsync("stream-1").Returns(_ => closing.Task);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var ending = _service.TickAsync();
        await WaitUntilAsync(() => _mediaStreams.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IMediaStreamService.CloseAsync)));

        _breakMusic.ClearReceivedCalls();
        Assert.True(await _service.PlayAdAsync(new AdPlayback { Visual = CreateStillAd(), Duration = TimeSpan.FromSeconds(12) }));

        var concluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<PlaybackChanged>(_ => concluded.TrySetResult());
        closing.SetResult();
        await ending.WaitAsync(TimeSpan.FromSeconds(5));
        await concluded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(_service.IsPlayingAd);
        await _breakMusic.Received(1).RestoreAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>What the ad service tells apart: a video ad whose render runs out of time fails as
    /// KH-STREAM-OPEN carrying the timeout, and leaves no ad up.</summary>
    [Fact]
    public async Task PlayAdAsync_AVideoWhoseRendererNeverAnswers_FailsCarryingTheTimeout()
    {
        _renderer.Pending = new TaskCompletionSource<MediaRendition?>().Task;

        var ad = _service.PlayAdAsync(CreateAd(TimeSpan.FromSeconds(10)));
        _clock.Advance(new PlaybackService.ServiceOptions().RenderTimeout + TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<KHostException>(() => ad.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("KH-STREAM-OPEN", error.ReferenceCode);
        Assert.IsType<TimeoutException>(error.InnerException);
        Assert.False(_service.IsPlayingAd);
    }

    /// <summary>The still's address is worked out before anything is touched: when that throws, no ad
    /// is left up "starting" (which Stop would refuse), and the bed is not left down.</summary>
    [Fact]
    public async Task PlayAdAsync_TheStillsAddressThrows_LeavesNoAdUpAndTheBedAsItWas()
    {
        _mediaStreams.BuildImageUrl(Arg.Any<Guid>()).Returns(_ => throw new InvalidOperationException("no address"));
        _breakMusic.ClearReceivedCalls();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.PlayAdAsync(new AdPlayback
        {
            Visual = CreateStillAd(), Audio = CreateAudio(), Duration = TimeSpan.FromSeconds(10),
        }));

        Assert.False(_service.IsPlayingAd);
        Assert.Equal(PlaybackState.Stopped, _service.State);
        Assert.IsType<PlaybackProgram.Idle>(_service.CurrentProgram);

        var bedDown = _breakMusic.ReceivedCalls().Count(c => c.GetMethodInfo().Name.StartsWith("Suspend", StringComparison.Ordinal));
        var bedBack = _breakMusic.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IBreakMusicService.RestoreAsync));
        Assert.True(bedDown <= bedBack, $"break music put down {bedDown} time(s), brought back {bedBack}");
    }

    // --- night log ---

    [Fact]
    public async Task NightLog_ASongThatRunsOut_IsRecordedAsSung_FromWhenItStarted()
    {
        var log = new RecordingNightLog();
        var service = MakeService(TimeSpan.Zero, nightLog: log);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMilliseconds(1);
        media.Artist = "The Band";
        performance.Pitch = -2;
        ArrangeSinger(performance.SingerId, "Priya");

        await service.LoadAsync(performance, media);
        var startedAt = Now;
        await service.PlayAsync();

        _clock.Advance(TimeSpan.FromMilliseconds(20));
        await service.TickAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var sung = Assert.Single(log.Events, e => e.Kind is NightEventKind.SongSung or NightEventKind.SongStopped);
        Assert.Equal(NightEventKind.SongSung, sung.Kind);
        Assert.Equal(startedAt, sung.OccurredAt);
        Assert.Equal(performance.SingerId, sung.SingerId);
        Assert.Equal("Media", sung.SongTitle);
        Assert.Equal("The Band", sung.SongArtist);
        Assert.Equal("key −2", sung.Note);
    }

    [Fact]
    public async Task NightLog_ASongStoppedPartWay_IsRecordedAsStopped()
    {
        var log = new RecordingNightLog();
        var service = MakeService(TimeSpan.Zero, nightLog: log);
        var (performance, media) = CreatePerformance();
        media.Duration = TimeSpan.FromMinutes(4);

        await service.LoadAsync(performance, media);
        await service.PlayAsync();
        await service.StopAsync();

        var stopped = Assert.Single(log.Events, e => e.Kind is NightEventKind.SongSung or NightEventKind.SongStopped);
        Assert.Equal(NightEventKind.SongStopped, stopped.Kind);
        Assert.Equal(240, stopped.SongSeconds);
    }

    [Fact]
    public async Task NightLog_ASongStoppedBeforeItPlayed_IsStoppedWithNothingPlayed()
    {
        var log = new RecordingNightLog();
        var service = MakeService(TimeSpan.Zero, nightLog: log);
        var (performance, media) = CreatePerformance();

        await service.LoadAsync(performance, media);
        await service.StopAsync();

        var stopped = Assert.Single(log.Events, e => e.Kind is NightEventKind.SongSung or NightEventKind.SongStopped);
        Assert.Equal(NightEventKind.SongStopped, stopped.Kind);
        Assert.Equal(0, stopped.PlayedSeconds);
        Assert.Null(stopped.WaitSeconds);
    }

    [Fact]
    public async Task NightLog_ALoadThatFails_IsRecordedAsAProblem()
    {
        var log = new RecordingNightLog();
        var service = MakeService(TimeSpan.Zero, nightLog: log);
        var (performance, media) = CreatePerformance();
        _mediaStreams
            .OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns<MediaStreamSession>(_ => throw new KHostException("The file is damaged.", "", "KH-TEST"));

        await Assert.ThrowsAnyAsync<Exception>(() => service.LoadAsync(performance, media));

        var failed = Assert.Single(log.Events);
        Assert.Equal(NightEventKind.LoadFailed, failed.Kind);
        Assert.Equal(media.Id, failed.MediaId);
    }
}
