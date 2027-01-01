using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen.SystemAudio;
using Microsoft.Extensions.Logging;

namespace KHost.LocalScreen;

internal sealed class ScreenIpcController : IAsyncDisposable
{
    private readonly IScreenClient _client;

    private readonly StreamMediaPlayer _player;

    private readonly ILogger<ScreenIpcController> _logger;

    private readonly SystemAudioFeed? _systemAudio;

    // Serialized so a load settles before a following Play, rather than racing on the page.
    private readonly SemaphoreSlim _commandGate = new(1, 1);

    /// <summary>Set as the screen closes; see <see cref="OnCommandReceived"/>.</summary>
    private bool _disposed;

    /// <summary>Long enough to ride out the first couple of automatic reconnect attempts.</summary>
    /// <remarks>Those recover in seconds; blanking on every blip is worse than a short wait.</remarks>
    private static readonly TimeSpan HostLostGrace = TimeSpan.FromSeconds(5);

    private readonly Lock _hostLostLock = new();
    private Timer? _hostLostTimer;
    private long _hostLostCountdown;
    private bool _hostLost;

    /// <summary>The page says a song or a bed ended once, and the host advances on nothing else. An
    /// end the link could not carry (skipped while re-registering, or lost with the connection) is
    /// kept here and sent again at every registration until the host has taken it.</summary>
    /// <remarks>Guarded by <see cref="_pendingLock"/>; sent under <see cref="_pendingGate"/>, so a
    /// registration and the end itself never both send one: a second bed end would take another
    /// track out of the host's pool.</remarks>
    private ScreenPlaybackState? _pendingEnd;
    private ScreenBackgroundState? _pendingBackgroundEnd;
    private readonly Lock _pendingLock = new();
    private readonly SemaphoreSlim _pendingGate = new(1, 1);

    public ScreenIpcController(
        IScreenClient client, StreamMediaPlayer player, ILogger<ScreenIpcController> logger, SystemAudioFeed? systemAudio = null)
    {
        _client = client;
        _player = player;
        _logger = logger;
        _systemAudio = systemAudio;

        _client.CommandReceived += OnCommandReceived;
        _client.StateChanged += OnClientStateChanged;
        _player.PlaybackEnded += OnPlaybackEnded;
        _player.HoldingChanged += OnHoldingChanged;
        _player.BackgroundEnded += OnBackgroundEnded;
    }

    /// <summary>Why the most recent registration attempt was refused, if it was; see
    /// <see cref="IScreenClient.LastRefusalReason"/>.</summary>
    public string? LastRefusalReason => _client.LastRefusalReason;

    /// <summary>The host asked for the window to close, as its own close button would.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Plays sound and picture, and stamps its reports in the host clock from the start.</summary>
    /// <param name="openCodecsOnly">The page's engine decodes no H.264 or AAC, as it reported when ready.</param>
    public async Task ConnectAsync(
        string serverUri, string screenId, byte[] authKey, bool openCodecsOnly, CancellationToken cancellationToken = default)
    {
        await _client.ConnectAsync(
            serverUri,
            screenId,
            new ScreenCapabilities { OpenCodecsOnly = openCodecsOnly },
            authKey,
            cancellationToken);

        await ResyncClockAsync(cancellationToken);
    }

    /// <summary>Clocks drift over a long night, and a stale offset skews every report stamp.</summary>
    public async Task ResyncClockAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _player.SetClockOffset(await _client.EstimateClockOffsetAsync(cancellationToken));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not estimate the clock offset to the host");
        }
    }

    private void OnClientStateChanged(object? sender, ScreenClientStateChangedEventArgs e)
    {
        _logger.LogInformation("IPC state: {Old} -> {New}", e.OldState, e.NewState);

        switch (e.NewState)
        {
            // Terminal: the client has stopped retrying, so there is nothing left to wait for.
            case ScreenClientState.Disconnected:
            case ScreenClientState.Error:
                SetHostLost(true);
                break;

            case ScreenClientState.Reconnecting:
                StartHostLostCountdown();
                break;

            // Registered again, so anything the drop kept from the host can go now.
            case ScreenClientState.Connected:
                SetHostLost(false);
                _ = SendPendingEndsAsync();
                break;
        }
    }

    private void StartHostLostCountdown()
    {
        lock (_hostLostLock)
        {
            _hostLostTimer?.Dispose();
            var countdown = ++_hostLostCountdown;
            _hostLostTimer = new Timer(_ => HostLostCountdownElapsed(countdown), null, HostLostGrace, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The countdown now running, so a tick can tell whether it is still the current one.</summary>
    internal long HostLostCountdown
    {
        get { lock (_hostLostLock) return _hostLostCountdown; }
    }

    /// <summary>A countdown ran out. Disposing a timer does not stop a tick it has already
    /// dispatched, so one that lands after the link came back (or after a newer countdown began)
    /// does nothing.</summary>
    internal void HostLostCountdownElapsed(long countdown) => SetHostLost(true, countdown);

    /// <summary>The host is this screen's clock and its only stop button.</summary>
    /// <remarks>Losing it pauses the song rather than leaving it running where nobody can reach it.</remarks>
    /// <param name="countdown">Set when a countdown's tick asks: it acts only if still current.</param>
    private void SetHostLost(bool lost, long? countdown = null)
    {
        lock (_hostLostLock)
        {
            if (countdown is { } asked && asked != _hostLostCountdown) return;

            // Any decision retires the countdown in flight.
            _hostLostCountdown++;
            _hostLostTimer?.Dispose();
            _hostLostTimer = null;

            if (_hostLost == lost) return;
            _hostLost = lost;
        }

        _player.SetHostLost(lost);
    }

    private async void OnCommandReceived(object? sender, ScreenCommandReceivedEventArgs e)
    {
        await _commandGate.WaitAsync();
        try
        {
            // The window has closed: a command that waited out the close has nothing left to drive.
            if (Volatile.Read(ref _disposed))
            {
                _logger.LogDebug("{Type} arrived as the screen closed; dropped", e.Command.GetType().Name);
                return;
            }

            _logger.LogInformation("Command received: {CommandType}", e.Command.GetType().Name);
            await ExecuteCommandAsync(e.Command);
        }
        catch (ObjectDisposedException ex) when (Volatile.Read(ref _disposed))
        {
            _logger.LogDebug(ex, "{Type} was cut short by the screen closing", e.Command.GetType().Name);
        }
        catch (Exception ex) { _logger.LogError(ex, "Error executing {Type}", e.Command.GetType().Name); }
        finally { _commandGate.Release(); }
    }

    private async Task ExecuteCommandAsync(IScreenCommand command)
    {
        ForgetEndsMovedPast(command);

        switch (command)
        {
            case CloseWindowCommand:
                _logger.LogInformation("Closed by the host");
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
            case LoadMediaCommand cmd:
                _player.LoadStream(cmd.StreamUrl, cmd.StreamStartOffset, cmd.Tempo, cmd.Stems, cmd.IsGraphicsOnly, cmd.ShortPieces, cmd.Reload, cmd.SongVolume, cmd.Graphics);
                break;
            case SetStemVolumeCommand cmd:
                _player.SetStemVolume(cmd.Role, cmd.Voice, cmd.Volume);
                break;
            case SetSongVolumeCommand cmd:
                _player.SetSongVolume(cmd.Volume);
                break;
            case SetShortPiecesCommand cmd:
                _player.SetShortPieces(cmd.Pieces);
                break;
            case PlayCommand:
                // Ahead of the play: the page also lets go, but no capture may run under a song.
                _systemAudio?.SongPlaying();
                _player.Play();
                break;
            case PauseCommand:
                _player.Pause();
                break;
            case StopCommand cmd:
                _player.Stop(cmd.FadeDuration);
                break;
            case SeekCommand cmd:
                _player.Seek(cmd.Position);
                break;
            case SetVolumeCommand cmd:
                _player.SetVolume(cmd.Volume);
                break;
            case LoadBackgroundCommand cmd:
                _player.LoadBackground(cmd.StreamUrl, cmd.AutoPlay, cmd.FadeIn);
                break;
            case PlayBackgroundCommand:
                _player.PlayBackground();
                break;
            case PauseBackgroundCommand:
                _player.PauseBackground();
                break;
            case StopBackgroundCommand cmd:
                _player.StopBackground(cmd.FadeDuration);
                break;
            case MuteBackgroundCommand cmd:
                _player.MuteBackground(cmd.Muted, cmd.Fade);
                break;
            case SetBackgroundVolumeCommand cmd:
                _player.SetBackgroundVolume(cmd.Volume);
                break;
            case ShowImageCommand cmd:
                _player.ShowImage(cmd.Url, cmd.Scaling, cmd.IsAd, cmd.Blank);
                break;
            case HideImageCommand cmd:
                _player.HideImage(cmd.ForSong, cmd.Blank);
                break;
            case SetScreenThemeCommand cmd:
                _player.SetScreenTheme(cmd);
                break;
            case HideNextSingerCommand:
                _player.HideNextSinger();
                break;
            case ShowNextSingerCommand cmd:
                _player.ShowNextSinger(cmd);
                break;
            case SetTimedLyricsCommand cmd:
                _player.SetTimedLyrics(cmd);
                break;
            case SetVisualizerCommand cmd:
                _player.SetVisualizer(cmd);
                break;
            case SetScreenLayoutCommand cmd:
                _player.SetScreenLayout(cmd);
                break;
            case SetScreenComponentCommand cmd:
                _player.SetScreenComponent(cmd);
                break;
            case SetScreenStateCommand cmd:
                _player.SetScreenState(cmd);
                break;
            case SetSystemAudioCommand cmd:
                _systemAudio?.SetAllowed(cmd.Allowed);
                break;
            default:
                _logger.LogWarning("Unhandled command: {Type}", command.GetType().Name);
                break;
        }

        // Overlay commands change nothing the host tracks, so a report would only be noise. A
        // background command is answered by nothing: the host acts only on a bed that has ended
        // (OnBackgroundEnded), and playback state would tell it the song had moved.
        if (IsTransportCommand(command))
            await SendCurrentStateAsync();
    }

    private static bool IsTransportCommand(IScreenCommand command) => command
        is LoadMediaCommand
        or PlayCommand
        or PauseCommand
        or StopCommand
        or SeekCommand
        or SetVolumeCommand
        or SetStemVolumeCommand
        or SetSongVolumeCommand
        or SetShortPiecesCommand;

    /// <summary>Kept whole, stamped when the song ended: the host drops an end sampled before its
    /// last load or seek, so a late resend can never retire a song it has since moved on to.</summary>
    private void OnPlaybackEnded(object? sender, EventArgs e)
    {
        lock (_pendingLock) { _pendingEnd = CurrentState(hasEnded: true); }
        _ = SendPendingEndsAsync();
    }

    private void OnHoldingChanged(object? sender, EventArgs e) => _ = SendCurrentStateAsync();

    private void OnBackgroundEnded(object? sender, EventArgs e)
    {
        lock (_pendingLock) { _pendingBackgroundEnd = new ScreenBackgroundState { HasEnded = true }; }
        _ = SendPendingEndsAsync();
    }

    /// <summary>A load plays out to an end of its own, and a stopped bed is one the host has moved
    /// past, so an older end kept for the host no longer describes what is on the screen.</summary>
    private void ForgetEndsMovedPast(IScreenCommand command)
    {
        lock (_pendingLock)
        {
            if (command is LoadMediaCommand)
                _pendingEnd = null;
            else if (command is LoadBackgroundCommand or StopBackgroundCommand)
                _pendingBackgroundEnd = null;
        }
    }

    /// <summary>Sends each kept end, letting it go only once the host has taken it.</summary>
    private async Task SendPendingEndsAsync()
    {
        // Detached on every path, so a screen closing meanwhile must not throw out of here.
        try { await _pendingGate.WaitAsync(); }
        catch (ObjectDisposedException) { return; }

        try
        {
            ScreenPlaybackState? end;
            lock (_pendingLock) { end = _pendingEnd; }

            if (end is not null && await TrySendEndAsync(end))
                lock (_pendingLock) { if (ReferenceEquals(_pendingEnd, end)) _pendingEnd = null; }

            ScreenBackgroundState? bedEnd;
            lock (_pendingLock) { bedEnd = _pendingBackgroundEnd; }

            if (bedEnd is not null && await TrySendEndAsync(bedEnd))
                lock (_pendingLock) { if (ReferenceEquals(_pendingBackgroundEnd, bedEnd)) _pendingBackgroundEnd = null; }
        }
        finally
        {
            try { _pendingGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task<bool> TrySendEndAsync(IScreenState end)
    {
        try
        {
            if (await _client.SendStateAsync(end)) return true;

            _logger.LogInformation("{State} kept for the host: the screen is not registered right now", end.GetType().Name);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{State} kept for the host: the send failed", end.GetType().Name);
        }

        return false;
    }

    /// <summary>Ticks of the 1 s report without a page sample before the page counts as silent.</summary>
    private const int SilentPageTicks = 3;

    // Touched only by the 1 s report, whose ticks run one after another.
    private long _pageReportsAtLastTick;
    private int _silentTicks;

    /// <summary>The 1 s report: the page's latest sample, sent only when the page has reported since
    /// the last tick. A page that has gone silent (its renderer crashed or hung) would otherwise have
    /// its last sample repeated, which the host works forward as a song still playing.</summary>
    public async Task SendPeriodicStateAsync()
    {
        var reports = _player.PageReports;

        if (reports == _pageReportsAtLastTick)
        {
            if (++_silentTicks == SilentPageTicks)
                _logger.LogWarning(
                    "The screen page has sent no playback report for {Seconds}s (crashed, hung or hidden); its last one is not repeated to the host",
                    SilentPageTicks);
            return;
        }

        if (_silentTicks >= SilentPageTicks)
            _logger.LogInformation("The screen page is reporting again");

        _silentTicks = 0;
        _pageReportsAtLastTick = reports;
        await SendCurrentStateAsync();
    }

    /// <summary>The page loaded again (a reload, or brought back after its renderer died) and holds
    /// nothing that was drawn on it, so the host is asked to draw everything again.</summary>
    /// <remarks>Detached by its caller, so nothing may escape.</remarks>
    public async Task RedrawPageAsync()
    {
        // The new page plays nothing until the host says so; the old page's last sample is not its.
        _player.ForgetPageState();

        bool lost;
        lock (_hostLostLock) lost = _hostLost;

        // Nothing to register on; the host draws everything when the link comes back.
        if (lost)
        {
            _player.SetHostLost(true);
            return;
        }

        try
        {
            if (!await _client.RegisterAgainAsync())
                _logger.LogInformation("The host draws the page again once the link to it is back");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not ask the host to draw the page again");
        }
    }

    public async Task SendCurrentStateAsync()
    {
        var state = CurrentState(hasEnded: false);

        // Detached on every path that calls it, so nothing may escape. The next report replaces a
        // lost one within a second; an end never comes this way.
        try
        {
            await _client.SendStateAsync(state);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A playback report did not reach the host");
        }
    }

    /// <param name="hasEnded">True only for the report of the song playing out.</param>
    private ScreenPlaybackState CurrentState(bool hasEnded) => new()
    {
        StreamUrl = _player.Info?.FilePath,
        IsPlaying = _player.IsPlaying,
        Position = _player.Position,
        SampledAtUtc = _player.SampledAtUtc,
        HasEnded = hasEnded,
        IsHolding = _player.IsHolding,
    };

    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref _disposed, true);
        _client.CommandReceived -= OnCommandReceived;
        _client.StateChanged -= OnClientStateChanged;

        lock (_hostLostLock)
        {
            _hostLostTimer?.Dispose();
            _hostLostTimer = null;
        }
        _player.PlaybackEnded -= OnPlaybackEnded;
        _player.HoldingChanged -= OnHoldingChanged;
        _player.BackgroundEnded -= OnBackgroundEnded;
        await _client.DisconnectAsync();
        if (_client is IAsyncDisposable disposable) await disposable.DisposeAsync();
        // _commandGate is left undisposed on purpose: a command still inside it, or queued behind
        // it, releases it after this, and an async void throwing ObjectDisposedException ends the
        // process instead of letting it exit cleanly. A SemaphoreSlim whose wait handle is never
        // read holds nothing that needs disposing.
        _pendingGate.Dispose();
    }
}
