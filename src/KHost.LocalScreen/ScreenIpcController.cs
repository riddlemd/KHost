using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.Logging;

namespace KHost.LocalScreen;

internal sealed class ScreenIpcController : IAsyncDisposable
{
    private readonly IScreenClient _client;

    // Concrete: loading a host stream is not a file load, so it has no place on IMediaPlayer.
    private readonly StreamMediaPlayer _player;

    private readonly ILogger<ScreenIpcController> _logger;

    // Serialized so a load settles before a following Play, rather than racing on the page.
    private readonly SemaphoreSlim _commandGate = new(1, 1);

    /// <summary>Long enough to ride out the first couple of automatic reconnect attempts.</summary>
    /// <remarks>Those recover in seconds; blanking on every blip is worse than a short wait.</remarks>
    private static readonly TimeSpan HostLostGrace = TimeSpan.FromSeconds(5);

    private readonly Lock _hostLostLock = new();
    private Timer? _hostLostTimer;
    private bool _hostLost;

    public ScreenIpcController(IScreenClient client, StreamMediaPlayer player, ILogger<ScreenIpcController> logger)
    {
        _client = client;
        _player = player;
        _logger = logger;

        _client.CommandReceived += OnCommandReceived;
        _client.StateChanged += OnClientStateChanged;
        _player.PlaybackEnded += OnPlaybackEnded;
        _player.HoldingChanged += OnHoldingChanged;
        _player.BackgroundEnded += OnBackgroundEnded;
    }

    /// <summary>Why the most recent registration attempt was refused, if it was; see
    /// <see cref="IScreenClient.LastRefusalReason"/>.</summary>
    public string? LastRefusalReason => _client.LastRefusalReason;

    /// <summary>Plays sound and picture, and stamps its reports in the host clock from the start.</summary>
    /// <param name="openCodecsOnly">The page's engine decodes no H.264 or AAC, as it reported when ready.</param>
    public async Task ConnectAsync(
        string serverUri, string screenId, byte[] authKey, bool openCodecsOnly, CancellationToken cancellationToken = default)
    {
        await _client.ConnectAsync(
            serverUri,
            screenId,
            new ScreenCapabilities { SupportsAudio = true, SupportsVideo = true, OpenCodecsOnly = openCodecsOnly },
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

            case ScreenClientState.Connected:
                SetHostLost(false);
                break;
        }
    }

    private void StartHostLostCountdown()
    {
        lock (_hostLostLock)
        {
            _hostLostTimer?.Dispose();
            _hostLostTimer = new Timer(_ => SetHostLost(true), null, HostLostGrace, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The host is this screen's clock and its only stop button.</summary>
    /// <remarks>Losing it pauses the song rather than leaving it running where nobody can reach it.</remarks>
    private void SetHostLost(bool lost)
    {
        lock (_hostLostLock)
        {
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
            _logger.LogInformation("Command received: {CommandType}", e.Command.GetType().Name);
            await ExecuteCommandAsync(e.Command);
        }
        catch (Exception ex) { _logger.LogError(ex, "Error executing {Type}", e.Command.GetType().Name); }
        finally { _commandGate.Release(); }
    }

    private async Task ExecuteCommandAsync(IScreenCommand command)
    {
        switch (command)
        {
            case LoadMediaCommand cmd:
                _player.LoadStream(cmd.StreamUrl, cmd.StreamStartOffset, cmd.Tempo, cmd.Stems, cmd.IsGraphicsOnly);
                break;
            case SetStemVolumeCommand cmd:
                _player.SetStemVolume(cmd.Role, cmd.Voice, cmd.Volume);
                break;
            case PlayCommand:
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
                _player.Volume = cmd.Volume;
                break;
            case LoadBackgroundCommand cmd:
                _player.LoadBackground(cmd.StreamUrl, cmd.AutoPlay);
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
            case SetBackgroundVolumeCommand cmd:
                _player.BackgroundVolume = cmd.Volume;
                break;
            case ShowImageCommand cmd:
                _player.ShowImage(cmd.Url, cmd.Scaling);
                break;
            case HideImageCommand:
                _player.HideImage();
                break;
            case SetScreenThemeCommand cmd:
                _player.SetScreenTheme(cmd);
                break;
            case ShowNextSingerCommand cmd:
                _player.ShowNextSinger(cmd);
                break;
            case SetTimedLyricsCommand cmd:
                _player.SetTimedLyrics(cmd);
                break;
            case SetVisualiserCommand cmd:
                _player.SetVisualiser(cmd);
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
            default:
                _logger.LogWarning("Unhandled command: {Type}", command.GetType().Name);
                break;
        }

        // The bed reports on its own channel. Answering with playback state would tell the host
        // the song had moved because a background command arrived.
        if (IsBackgroundCommand(command))
            await SendBackgroundStateAsync(hasEnded: false);
        // Overlay commands change nothing the host tracks, so a report would only be noise.
        else if (IsTransportCommand(command))
            await SendCurrentStateAsync();
    }

    private static bool IsBackgroundCommand(IScreenCommand command) => command
        is LoadBackgroundCommand
        or PlayBackgroundCommand
        or PauseBackgroundCommand
        or StopBackgroundCommand
        or SetBackgroundVolumeCommand;

    private static bool IsTransportCommand(IScreenCommand command) => command
        is LoadMediaCommand
        or PlayCommand
        or PauseCommand
        or StopCommand
        or SeekCommand
        or SetVolumeCommand
        or SetStemVolumeCommand;

    private void OnPlaybackEnded(object? sender, EventArgs e) => _ = SendCurrentStateAsync(hasEnded: true);

    private void OnHoldingChanged(object? sender, EventArgs e) => _ = SendCurrentStateAsync();

    private void OnBackgroundEnded(object? sender, EventArgs e) => _ = SendBackgroundStateAsync(hasEnded: true);

    public async Task SendBackgroundStateAsync(bool hasEnded)
    {
        var state = new ScreenBackgroundState
        {
            StreamUrl = _player.BackgroundUrl,
            IsPlaying = _player.IsBackgroundPlaying,
            HasEnded = hasEnded,
        };

        try
        {
            await _client.SendStateAsync(state);
        }
        catch (InvalidOperationException)
        {
            // Not connected yet, or already torn down. State is resent on the next command.
        }
    }

    /// <param name="hasEnded">True only for the one report sent as the song plays out.</param>
    public async Task SendCurrentStateAsync(bool hasEnded = false)
    {
        var state = new ScreenPlaybackState
        {
            StreamUrl = _player.Info?.FilePath,
            IsPlaying = _player.IsPlaying,
            Position = _player.Position,
            Duration = _player.Duration,
            SampledAtUtc = _player.SampledAtUtc,
            HasEnded = hasEnded,
            IsHolding = _player.IsHolding,
        };

        try
        {
            await _client.SendStateAsync(state);
        }
        catch (InvalidOperationException)
        {
            // Not connected yet, or already torn down. State is resent on the next command.
        }
    }

    public async ValueTask DisposeAsync()
    {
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
        _commandGate.Dispose();
    }
}
