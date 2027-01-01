using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Domain.Services.Playback;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Common.Media;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Displays.LocalScreen.Components;
using KHost.Domain.Services.ShortMode;
using KHost.IPC.SignalR.Contracts;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>The local screen app, reached the same way every other display is.</summary>
/// <remarks>Core, not a plugin: this is the host's own transport, registered by the host.
/// <c>PluginLoader</c> must not bind it and it must never appear on the Plugins page — it simply
/// travels the path a plugin's display travels, so <c>PlaybackService</c> has one kind of thing to
/// drive.
///
/// <para>It owns everything the screen shows, not only the song: the layout and every component in
/// it (each answered by its own <see cref="IScreenComponentSource"/>, so nothing here knows any one
/// component), the venue's card or an ad's still, the song's timed words and the intro card ahead
/// of them. None of that is on <c>IDisplayProvider</c>, which is transport only. The host announces
/// what moved and this pulls the whole current state of whatever that message drives, so a screen that connects is sent everything afresh rather than a replay of what
/// it missed. It reads only what a plugin's display could read; encoding and the screen's commands
/// are its own.</para>
///
/// <para>Discovery here is not a sweep. There is nothing to find on a machine: starting discovery
/// launches a screen and it registers back, which is why <see cref="IsDiscovering"/> reports the
/// launch rather than a search.</para></remarks>
public sealed class LocalScreenDisplayProvider : IDisplayProvider, IFadesInBackground, IMutesBackground, IStartsWithTheHost, ISongVolumeDisplay, IDrawsCdgGraphics, IDisposable
{
    /// <summary>The id a launched screen is given. One at a time, so one name is enough.</summary>
    internal const string LocalScreenId = "Screen 1";

    /// <summary>Full level, what a screen is sent on connect; the room's mixer sets the real one.</summary>
    private const float FullVolume = 1.0f;

    /// <summary>A screen takes seconds to register once launched; this is how long ConnectAsync
    /// waits for it before reporting a launch that never came back rather than a refusal.</summary>
    private static readonly TimeSpan DefaultRegistrationTimeout = TimeSpan.FromSeconds(10);

    /// <summary>One host action announces from several services in turn — a stop is the playback,
    /// the dequeue and the rotation — and a redraw read between two of them draws a queue that
    /// never existed. Long enough to span that run, short enough that nobody sees it.</summary>
    private static readonly TimeSpan DefaultRedrawSettle = TimeSpan.FromMilliseconds(50);

    /// <summary>Where the components' redraw bits start, above the whole-screen ones (see <see cref="ComponentFlag"/>).</summary>
    private const int ComponentShift = 16;

    private static readonly Overlay AllComponents =
        ScreenLayouts.Items.Aggregate(default(Overlay), (all, item) => all | ComponentFlag(item));

    /// <summary>Everything a screen that has just joined is owed.</summary>
    private static readonly Overlay Everything =
        Overlay.Volume | Overlay.Picture | Overlay.Theme | Overlay.Layout | Overlay.State | Overlay.SystemAudio | AllComponents;

    private readonly IScreenServer _screenServer;
    private readonly IReadOnlyList<IScreenProvider> _launchers;
    private readonly IVenuesService? _venuesService;
    private readonly IMessageBroker _broker;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly ILogger<LocalScreenDisplayProvider> _logger;

    // Resolved on use, never in the constructor: playback, and the services behind the marquee and
    // break music, take every IDisplayProvider, this one included.
    private readonly IServiceProvider? _services;

    // Serializes picture draws, which arrive from the load path and from several detached redraws.
    private readonly SemaphoreSlim _pictureLock = new(1, 1);

    /// <summary>The program the screen's picture was last drawn for; null until anything was.</summary>
    private PlaybackProgram? _pictured;

    // Serializes lyric sends: a load can come from a song starting and a screen rejoining at once.
    private readonly SemaphoreSlim _lyricsLock = new(1, 1);

    /// <summary>The song the words were read for, by identity: a rebuild reloads the same program.</summary>
    private PlaybackProgram.Playing? _lyricsFor;
    private TimedLyrics? _lyrics;

    /// <summary>The session the words last went to; a screen on a newer one holds none of them.</summary>
    private Guid? _lyricsSentOn;
    private readonly TimeSpan _registrationTimeout;

    private readonly LocalScreenVisualizer _visualizer;

    /// <summary>One per component, asked alike; built here so a cache one holds is this provider's.</summary>
    private readonly IReadOnlyList<IScreenComponentSource> _sources = ScreenComponentSources.Create();

    // What each overlay (each component apart) last put on this session's screen, as sent. Keyed to
    // the session because a screen that registers again holds nothing and must be sent all of it.
    private readonly Dictionary<string, string> _overlaysSent = [];
    private Guid? _overlaysSentOn;

    private readonly SettlingRedraw<Overlay> _redraw;

    private bool _launching;

    /// <summary>Answered by <see cref="OnScreenConnected"/> once a launch actually registers, and
    /// only by it: each ConnectAsync waits on it with its own timeout, so a second press while the
    /// first is still waiting shares it rather than leaving the first unanswered. Not reset to
    /// null afterwards: a stale completed source left here is harmless, and clearing it would race
    /// a ConnectAsync that just replaced it.</summary>
    private volatile TaskCompletionSource<bool>? _registering;

    /// <summary>The screen that is up, tracked from the events rather than read back.</summary>
    /// <remarks>This is load-bearing, not an optimization. <c>ConnectedDeviceId</c> and
    /// <c>Devices</c> are read during a Blazor render, and the server raises
    /// <c>ScreenDisconnected</c> while holding the very lock a read back would wait on. Blocking
    /// on it from the renderer's dispatcher deadlocks the circuit outright — the console goes
    /// blank and never recovers, with nothing thrown to say why. The events carry the connection,
    /// so nothing has to be asked for. Each registration gets its own session id, so a screen that
    /// comes back is known to hold nothing even under the same connection.</remarks>
    private volatile ScreenSession? _connected;

    /// <summary>Set by <see cref="NotifyDisconnectRequested"/>; read by <see cref="DisconnectWasRequested"/>.
    /// Cleared on the next registration, so a later unexpected drop is not blamed on an old request.</summary>
    private volatile bool _disconnectRequested;

    /// <summary>The stream the last load pointed the screen at, empty for a stems-only load, as the
    /// screen's reports spell it. An end reported against any other is the old stream's.</summary>
    private volatile string _loadedStreamUrl = string.Empty;

    /// <summary>The program the last load was for, so the same one opened again is sent as a reload.</summary>
    private volatile PlaybackProgram? _loadedProgram;

    /// <summary>The "Up next" card as last sent while the host has it up, null once withdrawn: a screen
    /// that joins is given it again, or the console says up over a screen showing none.</summary>
    private volatile ShowNextSingerCommand? _card;

    public LocalScreenDisplayProvider(
        ILogger<LocalScreenDisplayProvider> logger,
        IScreenServer screenServer,
        IEnumerable<IScreenProvider> launchers,
        IMessageBroker broker,
        IVenuesService? venuesService = null,
        TimeSpan? registrationTimeout = null,
        IServiceProvider? services = null,
        TimeSpan? redrawSettle = null,
        TimeProvider? time = null)
    {
        _logger = logger;
        _screenServer = screenServer;
        _launchers = [.. launchers];
        _broker = broker;
        _venuesService = venuesService;
        _registrationTimeout = registrationTimeout ?? DefaultRegistrationTimeout;
        _services = services;
        _visualizer = new LocalScreenVisualizer(
            logger, services, SendAsync, song => ReferenceEquals(song, _lyricsFor) ? _lyrics : null, ReadVenueSettingsAsync);
        _redraw = new SettlingRedraw<Overlay>(
            redrawSettle ?? DefaultRedrawSettle, RedrawAsync, ex => _logger.LogWarning(ex, "Could not redraw the screen"), time);

        _screenServer.ScreenConnected += OnScreenConnected;
        _screenServer.ScreenDisconnected += OnScreenDisconnected;
        _screenServer.StateReceived += OnStateReceived;

        // The venue owns where everything goes and how each component looks, and a layout being
        // edited shows as it changes: every component is read again against it.
        _subscriptions.Add(broker.Subscribe<SelectedVenueChanged>(
            _ => Redraw(Overlay.Layout | AllComponents | Overlay.IdleCard | Overlay.Visualizer | Overlay.Theme)));
        _subscriptions.Add(broker.Subscribe<ScreenLayoutDraftChanged>(_ => Redraw(Overlay.Layout | AllComponents)));
        // The words go again for the lyric bar, which rides them and follows the layout. Only the bar
        // can have moved, so the words already read are sent, not read again on every editor step.
        _subscriptions.Add(broker.Subscribe<ScreenLayoutDraftChanged>((_, _) => ReplaceTimedLyricsAsync(readAgain: false)));
        // The venue's colors fill in what a song's timing leaves unset, so the words on screen are read again.
        _subscriptions.Add(broker.Subscribe<SelectedVenueChanged>((_, _) => ReplaceTimedLyricsAsync()));

        // Each component hears what moves it; this only redraws the one that asked.
        foreach (var source in _sources)
        {
            var flag = ComponentFlag(source.Item);
            _subscriptions.Add(source.Watch(broker, () => Redraw(flag)));
        }

        // An edit to the venue's playlist, or to a preset it names, applies to the song under way, and
        // to the idle screen's visualization while nothing plays.
        _subscriptions.Add(broker.Subscribe<VisualisationPlaylistsChanged>(_ => Redraw(Overlay.Visualizer | Overlay.IdleCard)));
        _subscriptions.Add(broker.Subscribe<VisualiserPresetsChanged>(_ => Redraw(Overlay.Visualizer | Overlay.IdleCard)));

        // What is on the main channel decides the picture; who is at the mic decides the moment the
        // screen shows its components at.
        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => Redraw(Overlay.Picture | Overlay.State)));

        // How the words are adjusted moved, so the song on screen gets them again, mid-song.
        _subscriptions.Add(broker.Subscribe<TimedLyricsSettingsChanged>((_, _) => ReplaceTimedLyricsAsync()));
        _subscriptions.Add(broker.Subscribe<ShortPlaybackChanged>((_, _) => RetimeShortVersionAsync()));

        // App Settings save live: the screen is told at once (a save that changes nothing resends nothing).
        if (services?.GetService<IOptionsMonitor<LocalScreenProvider.ServiceOptions>>()?.OnChange(_ => Redraw(Overlay.SystemAudio))
            is { } optionsChanges)
            _subscriptions.Add(optionsChanges);
        _subscriptions.Add(broker.Subscribe<NextSingerAnnounced>((announced, _) => ShowNextSingerAsync(announced.Card)));
        // Awaited, so the host's button settles once the card is down.
        _subscriptions.Add(broker.Subscribe<NextSingerWithdrawn>(async (_, _) =>
        {
            _card = null;
            await SendAsync(new HideNextSingerCommand());
            await DrawPictureAsync(PictureCause.CardWithdrawn, new VenueRead(ReadSelectedVenueAsync));
        }));
    }

    /// <summary>What it is, not where it is. "This computer" read as a location a host might be
    /// choosing between, next to receivers that really are places in the room.</summary>
    public string Name => "Local Display";

    /// <summary>The screen's own report of where the song is, timestamped against its measured offset.</summary>
    /// <remarks>Raised on the hub thread, as the server raises it; a handler must not wait on anything.</remarks>
    public event EventHandler<DisplayPlaybackStatus>? PlaybackStatusChanged;

    /// <summary>The second channel's track played out on its own, so whoever filled it owes another.</summary>
    /// <remarks>Domain-only: the second channel has no timeline in the contract, and only the
    /// library's break music, which rides it through this provider, needs to hear this.</remarks>
    public event EventHandler? BackgroundTrackEnded;

    /// <summary>The song played out to its end on the screen, reported once, stamped at the end.</summary>
    /// <remarks>Domain-only, as <see cref="BackgroundTrackEnded"/> is: <see cref="DisplayPlaybackStatus"/>
    /// has no way to say it, and <c>PlaybackService</c> concludes the song on it as well as on its
    /// clock. An end against a stream other than the one last loaded is dropped here.</remarks>
    public event EventHandler<DisplayPlaybackStatus>? SongEnded;

    /// <summary>The screen is holding the song back before its start, raised in place of
    /// <see cref="PlaybackStatusChanged"/> for as long as the hold runs.</summary>
    /// <remarks>Domain-only, for the same reason: the hold is this host's own setting, and the
    /// playhead must sit at the song's zero through it rather than run on and jump back.</remarks>
    public event EventHandler<DisplayPlaybackStatus>? HoldingBeforeSong;

    // --- finding devices ---

    /// <summary>True only while a launch is in flight; a screen takes seconds to register.</summary>
    public bool IsDiscovering => _launching;

    /// <summary>Nothing to find on this machine: the host launches the screen and it registers back.</summary>
    public bool SearchesForDevices => false;

    public IReadOnlyList<DisplayDevice> Devices
    {
        get
        {
            var connected = ConnectedScreen();

            return
            [
                new DisplayDevice
                {
                    Id = connected?.ScreenId ?? LocalScreenId,
                    Name = Name,

                    // The row's second line, which is where "where" belongs.
                    Model = "This computer",
                    IsConnected = connected is not null,

                    SupportsAudio = true,
                    SupportsVideo = true,

                    // It owns its own mixer, so a stop rides down instead of cutting.
                    SupportsFade = true,
                },
            ];
        }
    }

    /// <summary>Opens a screen, rather than looking for one.</summary>
    public async Task StartDiscoveryAsync(CancellationToken cancellationToken = default)
    {
        if (_launching || ConnectedScreen() is not null) return;

        var launcher = _launchers.FirstOrDefault(p => p.IsAvailable);
        if (launcher is null)
        {
            _logger.LogWarning("No screen provider is available to launch a screen");
            return;
        }

        _launching = true;
        Announce();

        try
        {
            await launcher.LaunchAsync(LocalScreenId, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not launch a screen");
        }
        finally
        {
            _launching = false;
            Announce();
        }
    }

    /// <summary>Nothing is being swept, so there is nothing to stop.</summary>
    public Task StopDiscoveryAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    // --- connection ---

    public string? ConnectedDeviceId => ConnectedScreen()?.ScreenId;

    /// <summary>One per registration, so a screen that drops and comes back is a new session that
    /// holds nothing, and the host hands it the song again.</summary>
    public Guid? SessionId => _connected?.Id;

    /// <summary>True once <see cref="NotifyDisconnectRequested"/> ran for the screen now gone, so
    /// <c>PlaybackService</c> can tell a deliberate hand-off (Turn Off, a switch, host shutdown)
    /// from the screen disappearing on its own. Not part of <see cref="IDisplayProvider"/>: a
    /// plugin display's own disconnect keeps logging as an unexpected loss.</summary>
    public bool DisconnectWasRequested => _disconnectRequested;

    /// <summary>Opens the screen if it is not already up. Refused while a different one is.</summary>
    /// <remarks>Launching only starts the process; the screen still has to register back over IPC,
    /// which takes seconds. Answering as soon as the launch call returns reported a launch that
    /// was about to succeed as a refusal, so this waits for the registration itself instead.</remarks>
    public async Task<bool> ConnectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (ConnectedScreen() is { } already)
            return already.ScreenId == deviceId;

        // Set before the launch starts: OnScreenConnected can run on the hub thread before this
        // method gets back from awaiting the launch, and a waiter created after that moment would
        // sit unanswered.
        var registered = _registering is { Task.IsCompleted: false } pending
            ? pending
            : new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _registering = registered;

        await StartDiscoveryAsync(cancellationToken);

        if (ConnectedScreen() is not null)
            return true;

        try
        {
            return await registered.Task.WaitAsync(_registrationTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        NotifyDisconnectRequested();

        foreach (var launcher in _launchers)
        {
            try { launcher.CloseSpawnedScreens(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not close the screen"); }
        }

        Announce();

        return Task.CompletedTask;
    }

    /// <summary>Marks the loss that follows as one the host asked for. Called from
    /// <see cref="DisconnectAsync"/> for a Turn Off or a switch, and directly by the host's
    /// shutdown path, which closes the screen process without going through it.</summary>
    public void NotifyDisconnectRequested() => _disconnectRequested = true;

    // --- transport ---

    /// <summary>Takes the stems and draws the words itself, so it wants neither mixed nor burned in.</summary>
    /// <remarks>Every engine behind a screen decodes Vorbis, so it can take the stems whole and ride
    /// their levels rather than making the host re-encode to move one. Whether it decodes H.264 is
    /// the screen's own report from registration.</remarks>
    public RenderTarget DescribeTarget() => new()
    {
        MixesStems = true,
        BurnLyrics = false,
        OpenCodecsOnly = ConnectedScreen()?.Capabilities?.OpenCodecsOnly ?? false,
    };

    /// <summary>The page draws a CD+G from its bytes (<c>screen-ui/cdg-picture.js</c>), so a venue can
    /// show its own background through the disc's; only while a screen is up to draw it.</summary>
    public bool DrawsCdgGraphics => ConnectedScreen() is not null;

    /// <summary>Sent whole, so the stems ride along with it; the page mixes when there are any.</summary>
    public async Task LoadAsync(DisplayLoad load, CancellationToken cancellationToken = default)
    {
        var venue = new VenueRead(ReadSelectedVenueAsync);

        // Ahead of the load, so the venue's card is down before the song's first frame.
        await DrawPictureAsync(PictureCause.ProgramMoved, venue);
        _loadedStreamUrl = load.StreamUrl ?? string.Empty;
        var program = _services?.GetService<IPlaybackService>()?.CurrentProgram;

        // By identity, as the words are: a key change, a play during a stop's fade and a screen
        // rejoining reopen the same program, and only a new one takes the "Up next" card down.
        var reload = program is not null && ReferenceEquals(program, _loadedProgram);
        _loadedProgram = program;

        await SendAsync(ToCommand(load, IsGraphicsOnly(program), ShortPiecesFor(program), reload,
            _services?.GetService<ISongVolumes>()?.Loaded ?? SongVolumeLevels.Default, GraphicsFor(load)));

        // After the load and before play, which every caller sends after this returns: a screen
        // holds the words until the next load, and one given them mid-song would light every
        // syllable already sung at once.
        await SendTimedLyricsAsync();

        // After the words, which it is decided on.
        await _visualizer.SendAsync(load, venue.SettingsAsync);
    }

    public Task PlayAsync(CancellationToken cancellationToken = default) => SendAsync(new PlayCommand());
    public Task PauseAsync(CancellationToken cancellationToken = default) => SendAsync(new PauseCommand());
    public Task StopAsync(TimeSpan? fade = null, CancellationToken cancellationToken = default)
        => SendAsync(new StopCommand { FadeDuration = fade });

    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
        => SendAsync(new SeekCommand { Position = position });

    public Task SetVolumeAsync(float volume, CancellationToken cancellationToken = default)
        => SendAsync(new SetVolumeCommand { Volume = volume });

    /// <summary>The page rides the level itself; false only when the send did not land.</summary>
    public Task<bool> SetStemVolumeAsync(StemLevel level, CancellationToken cancellationToken = default)
        => SendAsync(new SetStemVolumeCommand { Role = level.Role, Voice = level.Voice, Volume = level.Volume });

    /// <summary>The page rides the song's level on its own mix; false only when the send did not land.</summary>
    public Task<bool> SetSongVolumeAsync(int volume, CancellationToken cancellationToken = default)
        => SendAsync(new SetSongVolumeCommand { Volume = SongVolumeLevels.Clamp(volume) });

    // --- the second audio channel ---

    public Task LoadBackgroundAsync(BackgroundLoad background, CancellationToken cancellationToken = default)
        => SendAsync(new LoadBackgroundCommand { StreamUrl = background.StreamUrl, AutoPlay = background.AutoPlay });

    public Task LoadBackgroundAsync(BackgroundLoad background, TimeSpan fadeIn, CancellationToken cancellationToken = default)
        => SendAsync(new LoadBackgroundCommand
        {
            StreamUrl = background.StreamUrl,
            AutoPlay = background.AutoPlay,
            FadeIn = fadeIn > TimeSpan.Zero ? fadeIn : null,
        });

    public Task PlayBackgroundAsync(CancellationToken cancellationToken = default)
        => SendAsync(new PlayBackgroundCommand());

    public Task PauseBackgroundAsync(CancellationToken cancellationToken = default)
        => SendAsync(new PauseBackgroundCommand());

    public Task StopBackgroundAsync(TimeSpan? fade = null, CancellationToken cancellationToken = default)
        => SendAsync(new StopBackgroundCommand { FadeDuration = fade });

    public Task MuteBackgroundAsync(bool muted, TimeSpan fade, CancellationToken cancellationToken = default)
        => SendAsync(new MuteBackgroundCommand { Muted = muted, Fade = fade > TimeSpan.Zero ? fade : TimeSpan.Zero });

    // --- plumbing ---

    internal static LoadMediaCommand ToCommand(
        DisplayLoad load, bool isGraphicsOnly = false, IReadOnlyList<ShortPiece>? shortPieces = null, bool reload = false,
        int songVolume = SongVolumeLevels.Default, ScreenGraphics? graphics = null) => new()
    {
        StreamUrl = load.StreamUrl,
        StreamStartOffset = load.StartOffset,
        Tempo = load.Tempo,
        Stems = load.Stems,
        IsGraphicsOnly = isGraphicsOnly,
        // Only with stems: the page jumps between pieces in its own mix, and has nothing to jump in a stream.
        ShortPieces = load.Stems.Count > 0 ? shortPieces : null,
        Reload = reload,
        // Only with stems: a stream carries the song's level already, baked in by the host's encode.
        SongVolume = load.Stems.Count > 0 ? SongVolumeLevels.Clamp(songVolume) : SongVolumeLevels.Default,
        // Only beside a stream: the graphics are drawn over its sound, on its clock.
        Graphics = load.StreamUrl is not null ? graphics : null,
    };

    /// <summary>The CD+G graphics the page draws itself over the load's stream (the audio alone, opened
    /// for a venue showing its own background through a disc); null for any other load.</summary>
    /// <remarks>Asked of the stream service by URL, as the host's own mix of stems is: the load
    /// carries only addresses, and the graphics' address is the screen's business, not a plugin's.</remarks>
    internal ScreenGraphics? GraphicsFor(DisplayLoad load)
        => load.StreamUrl is { } stream && _services?.GetService<IDrawnGraphicsStreamService>()?.GraphicsFor(stream) is { } url
            ? new ScreenGraphics(ScreenGraphics.CdgKind, url)
            : null;

    /// <summary>The loaded song's short timeline, when it plays one (Beta: short mode); never another song's.</summary>
    private ShortTimeline? ShortTimelineFor(Media media)
        => _services?.GetService<IShortPlayback>()?.TimelineFor(media.Id);

    private IReadOnlyList<ShortPiece>? ShortPiecesFor(PlaybackProgram? program)
        => program is PlaybackProgram.Playing { Media: { } media } && ShortTimelineFor(media) is { } timeline
            ? [.. timeline.Pieces.Select(piece => new ShortPiece(piece.From, piece.To))]
            : null;

    /// <summary>A cut switched mid-song: the page swaps its pieces and the words move with them.</summary>
    /// <remarks>Only once this song's words are on the screen. Set at load, before then, the load
    /// itself carries both.</remarks>
    private async Task RetimeShortVersionAsync()
    {
        if (_services?.GetService<IPlaybackService>()?.CurrentProgram is not PlaybackProgram.Playing { Performance: not null } song
            || !ReferenceEquals(song, _lyricsFor) || _lyricsSentOn is null
            || ShortPiecesFor(song) is not { } pieces)
            return;

        await SendAsync(new SetShortPiecesCommand { Pieces = pieces });
        await ReplaceTimedLyricsAsync();
    }

    /// <summary>Whether the program loading is CD+G, loose or zipped, whose picture the screen scales unsmoothed.</summary>
    /// <remarks>Read off the program because the load carries only URLs; the program is set before
    /// a display is asked to load it.</remarks>
    internal static bool IsGraphicsOnly(PlaybackProgram? program)
        => program is PlaybackProgram.Playing { Media.FilePath: { } path } && MediaFormats.IsCompactDiscGraphics(path);

    /// <summary>A failed send never costs the song: a screen that has gone is not an error here.</summary>
    private async Task<bool> SendAsync(IScreenCommand command)
    {
        try
        {
            await _screenServer.BroadcastCommandAsync(command);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send {Command} to the screen", command.GetType().Name);
            return false;
        }
    }

    /// <summary>Sends an overlay unless this session's screen already shows exactly that.</summary>
    /// <remarks>Compared as sent, not by reference or record equality: a rebuilt command is a new
    /// object, and the marquee carries a list, which a record compares by reference. Each component
    /// is its own overlay, though one command type carries them all.</remarks>
    private async Task SendOverlayAsync(IScreenCommand command)
    {
        var type = command.GetType();
        var key = command is SetScreenComponentCommand component ? $"{type.Name}:{component.Item}" : type.Name;
        var drawn = JsonSerializer.Serialize(command, type);
        var session = _connected?.Id;

        lock (_overlaysSent)
        {
            if (_overlaysSentOn != session)
            {
                _overlaysSent.Clear();
                _overlaysSentOn = session;
            }

            // With no screen up there is nothing it could already be showing.
            if (session is not null && _overlaysSent.TryGetValue(key, out var last) && last == drawn)
                return;

            _overlaysSent[key] = drawn;
        }

        if (await SendAsync(command)) return;

        // Forgotten, so the next redraw tries again rather than trusting a send that never landed.
        lock (_overlaysSent)
        {
            if (_overlaysSentOn == session && _overlaysSent.TryGetValue(key, out var recorded) && recorded == drawn)
                _overlaysSent.Remove(key);
        }
    }

    /// <summary>The App Setting; on when none is registered, as it is by default.</summary>
    private bool FollowsComputerSound()
        => _services?.GetService<IOptionsMonitor<LocalScreenProvider.ServiceOptions>>()?.CurrentValue.FollowComputerSound ?? true;

    /// <summary>A field read, deliberately: see <see cref="_connected"/>.</summary>
    private IScreenConnection? ConnectedScreen() => _connected?.Connection;

    /// <summary>Gives the screen the words for the song now loading, or clears the last song's.</summary>
    /// <remarks>Read once per song and resent only to a screen that has not had them: a rebuild at a
    /// new key reloads the same program onto a screen still holding them. An ad has no words and
    /// sends none. Never throws: a song whose timing cannot be read plays like one that has none,
    /// and a song with none still sends, or the screen keeps lighting the last song's.</remarks>
    private async Task SendTimedLyricsAsync()
    {
        var program = _services?.GetService<IPlaybackService>()?.CurrentProgram;

        if (program is PlaybackProgram.Playing { Performance: null })
        {
            await ClearSongWordsAsync();
            return;
        }

        if (program is not PlaybackProgram.Playing { Performance: not null } song)
            return;

        await _lyricsLock.WaitAsync();
        try
        {
            var session = _connected?.Id;

            if (!ReferenceEquals(song, _lyricsFor))
            {
                _lyricsFor = song;
                _lyrics = await ReadTimedLyricsAsync(song.Media);
            }
            else if (session == _lyricsSentOn)
            {
                return;
            }

            _lyricsSentOn = session;

            await SendAsync(await BuildTimedLyricsCommandAsync(song.Media, _lyrics, replacing: false));
        }
        finally
        {
            _lyricsLock.Release();
        }
    }

    /// <summary>Takes a song's words off a screen that is about to play an ad.</summary>
    /// <remarks>The words and their progress run on the song clock, which an ad restarts: left in
    /// place, the last song's bars would draw over the ad from its first frame. Sent only when a
    /// song's words were sent, so an ad after an ad, or on a fresh screen, sends nothing.</remarks>
    private async Task ClearSongWordsAsync()
    {
        await _lyricsLock.WaitAsync();
        try
        {
            if (_lyricsFor is null) return;

            _lyricsFor = null;
            _lyrics = null;
            _lyricsSentOn = null;

            await SendAsync(new SetTimedLyricsCommand { Lyrics = null });
        }
        finally
        {
            _lyricsLock.Release();
        }
    }

    /// <summary>Reads the loaded song's words again and hands them to a screen already holding the
    /// last read, which swaps them in without restarting anything.</summary>
    /// <remarks>Only for a song that had words: the adjustments work on words, so a song with none
    /// still has none. A screen that has not had this song's words yet gets them whole on its own
    /// load, which reads through the same service. Without <paramref name="readAgain"/> the words
    /// already read go again, for a change (the layout) that moves only what is built around them.</remarks>
    private async Task ReplaceTimedLyricsAsync(bool readAgain = true)
    {
        if (_services?.GetService<IPlaybackService>()?.CurrentProgram is not PlaybackProgram.Playing { Performance: not null } song)
            return;

        await _lyricsLock.WaitAsync();
        try
        {
            // A screen that has not had this song's words yet is sent them whole by its replay.
            var session = _connected?.Id;
            if (!ReferenceEquals(song, _lyricsFor) || session is null || session != _lyricsSentOn) return;

            if ((readAgain ? await ReadTimedLyricsAsync(song.Media) : _lyrics) is not { } lyrics) return;

            _lyrics = lyrics;

            await SendAsync(await BuildTimedLyricsCommandAsync(song.Media, lyrics, replacing: true));
        }
        finally
        {
            _lyricsLock.Release();
        }
    }

    /// <summary>A song's words with everything built around them: the intro card, the lead-in and the bars.</summary>
    private async Task<SetTimedLyricsCommand> BuildTimedLyricsCommandAsync(Media media, TimedLyrics? lyrics, bool replacing) => new()
    {
        Lyrics = lyrics,
        Intro = BuildIntroCard(media, lyrics),
        LeadInSeconds = LeadInGrace.PreRollSeconds(lyrics, await LeadInGraceSecondsAsync(media, lyrics)),
        Replacing = replacing,
        Progress = await BuildLyricProgressAsync(media, lyrics),
    };

    /// <summary>The song and its singer, shown until the words start; only for words drawn here.</summary>
    /// <remarks>Decided by the timing alone, never the format: a song whose picture carries its own
    /// words carries its own intro, and sends no timing. A timing with no pages has no first page
    /// for the card to give way to, and a song with no title has nothing to head it.</remarks>
    private ScreenIntroCard? BuildIntroCard(Media media, TimedLyrics? lyrics)
    {
        if (lyrics is not { Pages.Count: > 0 } || string.IsNullOrWhiteSpace(media.Title))
            return null;

        // The name playback settled at load, alias rule applied, so the card and the console agree.
        var singer = _services?.GetService<IPlaybackService>()?.CurrentSingerName;

        return new ScreenIntroCard
        {
            Title = media.Title.Trim(),
            Artist = string.IsNullOrWhiteSpace(media.Artist) ? null : media.Artist.Trim(),
            Singer = string.IsNullOrWhiteSpace(singer) ? null : singer.Trim(),
        };
    }

    /// <summary>Hands the screen the "Up next" card with what the venue wants behind it.</summary>
    /// <remarks>A one-shot: a venue edit while it is up reaches the next announcement, not this one.
    /// A visualization the venue cannot draw (no playlist, an empty one, a preset gone) falls back
    /// to <see cref="NextSingerBackground.Over"/>, what a venue that never chose gets.</remarks>
    private async Task ShowNextSingerAsync(NextSingerCard card)
    {
        var venue = new VenueRead(ReadSelectedVenueAsync);
        var background = (await venue.SettingsAsync())?.NextSingerBackground ?? NextSingerBackground.Over;
        SetVisualizerCommand? visualizer = null;

        if (background == NextSingerBackground.Visualisation)
        {
            visualizer = await _visualizer.ForNextSingerCardAsync(card, venue.SettingsAsync);
            if (visualizer is null) background = NextSingerBackground.Over;
        }

        var command = new ShowNextSingerCommand
        {
            Singer = card.Singer,
            Song = card.Song,
            Artist = card.Artist,
            Background = background,
            Visualizer = visualizer,
        };

        _card = command;
        await SendAsync(command);
    }

    /// <summary>The venue's lyric progress for these words, read on every send: a venue edit reaches
    /// the song already up through <see cref="SelectedVenueChanged"/>, which replaces the words.</summary>
    /// <remarks>A venue that cannot be read costs the progress, never the words.</remarks>
    private async Task<ScreenLyricProgress?> BuildLyricProgressAsync(Media media, TimedLyrics? lyrics)
    {
        if (lyrics is null) return null;

        try
        {
            var venue = new VenueRead(ReadSelectedVenueAsync);
            return ScreenLyricProgressBuilder.Build(await venue.SettingsAsync(), lyrics, media, await ReadLayoutAsync(venue),
                ShortTimelineFor(media)?.Length);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Showing '{Title}' without its lyric progress: the venue could not be read", media.Title);
            return null;
        }
    }

    /// <summary>The selected venue's grace (a host's own laid on), read on every send so a venue edit
    /// applies from the next song; a screen keeps the hold it started a song with when the words go again.</summary>
    /// <remarks>A venue that cannot be read costs the grace, never the words.</remarks>
    private async Task<int> LeadInGraceSecondsAsync(Media media, TimedLyrics? lyrics)
    {
        // Only words the screen draws are held for, so a song with none needs no read.
        if (lyrics is not { Pages.Count: > 0 }) return 0;

        try
        {
            return LeadInGrace.Of(await ReadVenueSettingsAsync());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Starting '{Title}' with no lead-in grace: the venue could not be read", media.Title);
            return 0;
        }
    }

    private async Task<TimedLyrics?> ReadTimedLyricsAsync(Media media)
    {
        if (_services?.GetService<ITimedLyricsService>() is not { } lyrics) return null;

        try
        {
            var read = await lyrics.GetTimedLyricsAsync(media.FilePath);

            // A short version's words are drawn against the short clock the page runs.
            return read is not null && ShortTimelineFor(media) is { } timeline ? timeline.Remap(read) : read;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the lyric timing for '{Title}'", media.Title);
            return null;
        }
    }

    /// <summary>Puts both channels at full level; the room's mixer sets the real one.</summary>
    /// <remarks>Sent on every connect so a screen never keeps a level from an earlier run.</remarks>
    private async Task ApplyVolumeAsync()
    {
        if (ConnectedScreen() is null) return;

        await SendAsync(new SetVolumeCommand { Volume = FullVolume });
        await SendAsync(new SetBackgroundVolumeCommand { Volume = FullVolume });
    }

    /// <summary>Pulls the current state of each overlay asked for and sends it whole.</summary>
    /// <remarks>Never throws: one overlay that cannot be built must not keep the rest off the screen.</remarks>
    private async Task RedrawAsync(Overlay overlays)
    {
        var venue = new VenueRead(ReadSelectedVenueAsync);

        if (overlays.HasFlag(Overlay.Volume))
        {
            try { await ApplyVolumeAsync(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not set the screen's volume"); }
        }

        if (overlays.HasFlag(Overlay.SystemAudio))
        {
            try { await SendOverlayAsync(new SetSystemAudioCommand { Allowed = FollowsComputerSound() }); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not tell the screen whether to listen to this computer's sound"); }
        }

        // Ahead of the overlays, which read the database: the picture is what the room notices late.
        if (overlays.HasFlag(Overlay.Connected))
            await DrawPictureAsync(PictureCause.Connected, venue);
        else if (overlays.HasFlag(Overlay.Picture))
            await DrawPictureAsync(PictureCause.ProgramMoved, venue);
        else if (overlays.HasFlag(Overlay.IdleCard))
            await DrawPictureAsync(PictureCause.VenueChanged, venue);

        // Ahead of what it colors, so a screen that has just joined draws them in the venue's colors.
        if (overlays.HasFlag(Overlay.Theme))
        {
            try { await SendOverlayAsync(ScreenOverlayBuilders.BuildScreenTheme(await venue.SettingsAsync())); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not send the venue's colors to the screen"); }
        }

        // After the picture and the colors it sits on and is drawn in. Sent as it was, so a card's
        // visualization does not take another turn in the rotation.
        if (overlays.HasFlag(Overlay.Connected) && _card is { } card)
            await SendAsync(card);

        if (overlays.HasFlag(Overlay.Visualizer))
            await _visualizer.SendAsync(load: null, venue.SettingsAsync);

        // Ahead of what the components show, so a screen that has just joined knows the moment.
        if (overlays.HasFlag(Overlay.State))
        {
            try
            {
                await SendOverlayAsync(ScreenOverlayBuilders.BuildScreenState(_services?.GetService<IPlaybackService>()));
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not tell the screen the moment"); }
        }

        if (overlays.HasFlag(Overlay.Layout) || (overlays & AllComponents) != 0)
            await DrawComponentsAsync(overlays, venue);
    }

    /// <summary>The layout, ahead of what it places, then each component owed, read against it.</summary>
    /// <remarks>One component that cannot be read keeps only itself off the screen. A component the
    /// layout leaves off is sent no content, so the screen holds nothing stale for it.</remarks>
    private async Task DrawComponentsAsync(Overlay overlays, VenueRead venue)
    {
        ScreenComponentContext context;
        try
        {
            context = new ScreenComponentContext(
                await venue.VenueAsync(), await ReadLayoutAsync(venue), _services, PerformanceUnderWay());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the venue's screen layout");
            return;
        }

        if (overlays.HasFlag(Overlay.Layout))
        {
            try { await SendOverlayAsync(ScreenOverlayBuilders.BuildScreenLayout(context.Venue?.Settings, context.Layout, DraftShowingFor(context.Venue))); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not send the venue's screen layout"); }
        }

        foreach (var source in _sources)
        {
            if (!overlays.HasFlag(ComponentFlag(source.Item))) continue;

            try
            {
                await SendOverlayAsync(new SetScreenComponentCommand
                {
                    Item = source.Item,
                    Content = await source.ReadPlacedAsync(context),
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not build the {Component} for the screen", ScreenComponents.Info(source.Item).Name);
            }
        }
    }

    /// <summary>Whether a draft is up for this venue, so the screen shows it as one.</summary>
    private bool DraftShowingFor(Venue? venue) => DraftFor(venue) is not null;

    /// <summary>The draft being edited for this venue, if one is up.</summary>
    private ScreenLayout? DraftFor(Venue? venue) =>
        venue is not null
        && _services?.GetService<IScreenLayoutDraftService>() is { } drafts
        && drafts.VenueId == venue.Id
            ? drafts.Draft
            : null;

    /// <summary>The layout on screen: a draft being edited for this venue, else the venue's own.</summary>
    private async Task<ScreenLayout> ReadLayoutAsync(VenueRead venueRead)
    {
        var venue = await venueRead.VenueAsync();
        if (DraftFor(venue) is { } draft)
            return ScreenLayouts.Normalise(draft);

        return ScreenLayouts.Resolve(venue?.Settings);
    }

    /// <summary>Someone is at the mic, playing or paused; an ad or an idle screen is not a song.</summary>
    private bool PerformanceUnderWay()
        => _services?.GetService<IPlaybackService>()?.CurrentPerformance is not null;

    private async Task<Venue?> ReadSelectedVenueAsync()
        => _venuesService is null ? null : await _venuesService.ReadSelectedVenueAsync();

    private async Task<Venue.VenueSettings?> ReadVenueSettingsAsync()
        => (await ReadSelectedVenueAsync())?.Settings;

    /// <summary>Puts up the venue's card, an ad's still, or takes either down for a song.</summary>
    /// <remarks>Drawn only when the program has moved, since PlaybackChanged also means a seek or a
    /// pause. A screen that has just connected gets the picture whatever it was last sent, and a
    /// venue edit redraws only the card: a still over a singer is worse than a stale one.</remarks>
    private async Task DrawPictureAsync(PictureCause cause, VenueRead venue)
    {
        if (_services?.GetService<IPlaybackService>() is not { } playback) return;

        await _pictureLock.WaitAsync();
        try
        {
            var program = playback.CurrentProgram;

            switch (cause)
            {
                case PictureCause.ProgramMoved when Equals(program, _pictured):
                case PictureCause.VenueChanged when program is not PlaybackProgram.Idle:
                // A song's or a video ad's picture is its stream; redrawing would put the placeholder over it.
                case PictureCause.CardWithdrawn when program is PlaybackProgram.Playing:
                    return;
            }

            // A joiner shows nothing until the song reloads onto it, so there is nothing to take down.
            // Left unrecorded: a load racing the connect would find the song pictured and keep the card up.
            if (cause == PictureCause.Connected && program is PlaybackProgram.Playing) return;

            _pictured = program;

            switch (program)
            {
                case PlaybackProgram.AdStill still:
                    _visualizer.LeaveIdle();
                    await _visualizer.TakeDownAsync();
                    // A joiner (a page reloaded mid-ad) has never seen the venue's card, and the ad's
                    // end puts that back on the page itself: with none held, the room read the
                    // placeholder until the host's card landed. Sent first, the ad's still replaces it.
                    // A venue showing a blank has no card: the ad itself carries the blank instead.
                    var blankUnder = false;
                    if (cause == PictureCause.Connected)
                    {
                        // Never at the cost of the ad itself.
                        try
                        {
                            blankUnder = (await venue.SettingsAsync())?.IdleScreen == IdleScreen.Blank;
                            if (!blankUnder) await DrawIdleCardAsync(venue, onlyACard: true);
                        }
                        catch (Exception ex) { _logger.LogWarning(ex, "Could not send the venue's card behind the ad"); }
                    }
                    await SendAsync(new ShowImageCommand { Url = still.ImageUrl, Scaling = still.Scaling, IsAd = true, Blank = blankUnder });
                    break;

                case PlaybackProgram.Playing:
                    _visualizer.LeaveIdle();
                    await SendAsync(new HideImageCommand { ForSong = true });
                    break;

                default:
                    await DrawIdleAsync(venue);
                    break;
            }
        }
        catch (Exception ex)
        {
            // Decoration: failing to draw it must not stop the queue moving on to the next singer.
            _logger.LogWarning(ex, "Could not draw the screen's picture");
        }
        finally
        {
            _pictureLock.Release();
        }
    }

    /// <summary>Between songs: the venue's idle visualization when it shows one and names a playlist with
    /// something to draw, else a blank when it shows one, else its card. Never the last song's visualizer.</summary>
    /// <remarks>The visualization goes first and the clear after it, so a screen never shows the
    /// placeholder text between the two; the clear drops a picture an earlier draw left up.</remarks>
    private async Task DrawIdleAsync(VenueRead venue)
    {
        if ((await venue.SettingsAsync())?.IdleScreen == IdleScreen.Blank)
        {
            // The blank goes first: taking an idle visualization down ahead of it shows the placeholder text.
            await SendAsync(new HideImageCommand { Blank = true });
            await _visualizer.SendIdleAsync(venue.SettingsAsync);
            return;
        }

        if (await _visualizer.SendIdleAsync(venue.SettingsAsync))
        {
            await SendAsync(new HideImageCommand());
            return;
        }

        await DrawIdleCardAsync(venue);
    }

    /// <summary>The venue's card while nothing is playing, or a clear screen when it has none.</summary>
    /// <param name="onlyACard">Sends nothing for a venue with no card, rather than the clear: a joiner
    /// holds no picture already, and a clear would put the placeholder up under an ad's still.</param>
    private async Task DrawIdleCardAsync(VenueRead read, bool onlyACard = false)
    {
        var venue = await read.VenueAsync();

        if (venue is null || await VenueBrandingImage.ReadAsync(venue.Settings.BrandingImageMediaId, _services) is not { } branding)
        {
            if (!onlyACard)
                await SendAsync(new HideImageCommand());
            return;
        }

        // The venue's scaling wins when set: the same picture can be the card in two rooms of
        // different shapes, and a host adjusting it here need not go edit the library image.
        await SendAsync(new ShowImageCommand
        {
            Url = branding.Url,
            Scaling = venue.Settings.BrandingImageScaling ?? branding.Media.ImageScaling,
        });
    }

    /// <summary>A component's own redraw bit, so one redraw owes exactly the components that moved.</summary>
    private static Overlay ComponentFlag(ScreenItem item) => (Overlay)(1L << (ComponentShift + (int)item));

    /// <summary>Detached, because broker handlers run one at a time and a redraw reads the database.</summary>
    private void Redraw(Overlay overlays) => _redraw.Request(overlays);

    // Raised on the hub thread with a plain EventHandler, so everything here that awaits is
    // detached: awaiting on it would be async void.
    private void OnScreenConnected(object? sender, ScreenConnectionEventArgs e)
    {
        _connected = new ScreenSession(e.Connection, Guid.NewGuid());
        _disconnectRequested = false;

        // Answers a ConnectAsync waiting on this launch; a screen that registers without anyone
        // waiting (a relaunch, or one recovering on its own) leaves this null and the call no-ops.
        _registering?.TrySetResult(true);

        Announce();

        // The whole current state, pulled fresh: a screen joining mid-show has been sent none of
        // it, and one that dropped and came back may still be drawing what has since changed.
        Redraw(Everything | Overlay.Connected);
    }

    /// <summary>Hands the screen's reports on as a display's: the song's clock, or the bed ending.</summary>
    private void OnStateReceived(object? sender, ScreenStateReceivedEventArgs e)
    {
        switch (e.State)
        {
            // Unsampled means the screen has no measured offset yet, and an unanchored report would
            // move the playhead by however long it spent in flight.
            case ScreenPlaybackState { SampledAtUtc: { } sampledAt } state:
                var status = new DisplayPlaybackStatus
                {
                    Position = state.Position,
                    IsPlaying = state.IsPlaying,
                    SampledAtUtc = sampledAt,
                };

                if (state.HasEnded)
                {
                    if ((state.StreamUrl ?? string.Empty) == _loadedStreamUrl)
                        SongEnded?.Invoke(this, status);
                    else
                        _logger.LogInformation("Dropped an end reported for {Stream}, which is no longer loaded", state.StreamUrl);
                }
                else if (state.IsHolding)
                    HoldingBeforeSong?.Invoke(this, status);
                else
                    PlaybackStatusChanged?.Invoke(this, status);
                break;

            case ScreenBackgroundState { HasEnded: true }:
                BackgroundTrackEnded?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    /// <summary>Matched on the connection, not the screen id: a screen coming back under the same
    /// id is already tracked by the time its old connection's disconnect arrives, and clearing on
    /// the id would take the live one down with the stale one.</summary>
    private void OnScreenDisconnected(object? sender, ScreenConnectionEventArgs e)
    {
        if (_connected?.Connection.ConnectionId == e.Connection.ConnectionId)
            _connected = null;

        Announce();
    }

    private void Announce() => _ = Task.Run(() => _broker.PublishAsync(new DisplaysChanged()));

    public void Dispose()
    {
        _screenServer.ScreenConnected -= OnScreenConnected;
        _screenServer.ScreenDisconnected -= OnScreenDisconnected;
        _screenServer.StateReceived -= OnStateReceived;
        _subscriptions.Dispose();
    }

    /// <summary>One registration of the screen; a screen that comes back is a new one.</summary>
    private sealed record ScreenSession(IScreenConnection Connection, Guid Id);

    /// <summary>The selected venue, read at most once for everything one pass draws.</summary>
    /// <remarks>Unguarded: a pass awaits each draw in turn. A failed read is kept, so each draw
    /// that wanted it fails inside its own guard.</remarks>
    private sealed class VenueRead(Func<Task<Venue?>> read)
    {
        private Task<Venue?>? _venue;

        public Task<Venue?> VenueAsync() => _venue ??= read();

        public async Task<Venue.VenueSettings?> SettingsAsync() => (await VenueAsync())?.Settings;
    }

    /// <summary>What a redraw owes besides the components, whose bits sit above these, one per
    /// <see cref="ScreenItem"/> (see <see cref="ComponentFlag"/>).</summary>
    [Flags]
    private enum Overlay : long
    {
        Volume = 1,

        /// <summary>The picture, redrawn only when the program has moved.</summary>
        Picture = 2,

        /// <summary>The venue's card or idle visualization, redrawn while it is what is up.</summary>
        IdleCard = 4,

        /// <summary>A screen that has just joined: the picture is drawn whatever was last sent.</summary>
        Connected = 8,

        /// <summary>Whether the playing song gets a visualizer; its own load decides it first.</summary>
        Visualizer = 16,

        /// <summary>The venue's colors for everything drawn besides the marquee.</summary>
        Theme = 32,

        /// <summary>Where every component goes on the screen.</summary>
        Layout = 64,

        /// <summary>Whether someone is singing, for the screen's moments.</summary>
        State = 128,

        /// <summary>Whether the screen may listen to this computer's sound (App Settings).</summary>
        SystemAudio = 256,
    }

    private enum PictureCause
    {
        ProgramMoved,
        VenueChanged,
        Connected,

        /// <summary>The next-singer card came down: whatever is pictured is drawn again over it.</summary>
        CardWithdrawn,
    }
}
