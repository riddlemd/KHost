using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace KHost.LocalScreen.SystemAudio;

/// <summary>Feeds this computer's own sound to the page while it asks for it: the idle visualization
/// and the "Up next" card's hear break music another app plays (Spotify, YouTube Music).</summary>
/// <remarks>The page decides when it wants it (its own break music, when playing, is tapped directly);
/// this only listens while the host allows it, the page asks and no song plays, and says so to the page
/// whenever that changes. A capture that fails falls back to the visualizer's own motion, never a crash.</remarks>
internal sealed class SystemAudioFeed : IDisposable
{
    private readonly ISystemAudioCapture _capture;
    private readonly ILogger _logger;
    private readonly Action<Action> _dispatch;
    private readonly Lock _lock = new();

    // Only the capture's thread writes chunks; a start resets it under the same lock.
    private readonly Lock _chunkLock = new();
    private readonly SystemAudioChunker _chunker = new();

    private bool _allowed;
    private bool _wanted;
    private bool _capturing;
    private bool _failed;
    private bool _warned;
    private bool _deliveredSinceStart;
    private bool _disposed;
    private bool? _announced;

    /// <param name="dispatch">Runs a start or stop off the caller's thread, one after another (the
    /// page's messages arrive on the window's own thread, and opening a device can take a moment).</param>
    public SystemAudioFeed(ISystemAudioCapture capture, ILogger logger, Action<Action>? dispatch = null)
    {
        _capture = capture;
        _logger = logger;
        _dispatch = dispatch ?? SerialQueue();

        _capture.DataAvailable += OnDataAvailable;
        _capture.Failed += OnFailed;
        _capture.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    /// <summary>Set once the page is up; delivers a JSON message to it.</summary>
    public Action<string>? SendToPage { get; set; }

    /// <summary>Whether the page may ask: the host allows it, this computer can, and it has not failed.</summary>
    public bool Available
    {
        get { lock (_lock) return AvailableLocked; }
    }

    /// <summary>Whether it is listening now.</summary>
    public bool Capturing
    {
        get { lock (_lock) return _capturing; }
    }

    private bool AvailableLocked => _capture.IsSupported && _allowed && !_failed && !_disposed;

    /// <summary>The host's App Setting, sent on every connect and whenever it is saved.</summary>
    public void SetAllowed(bool allowed)
    {
        bool moved;
        lock (_lock)
        {
            moved = _allowed != allowed;
            _allowed = allowed;
        }

        // Unsupported computers stay quiet: the host sends it everywhere, and nothing is captured there.
        if (moved && _capture.IsSupported && allowed)
            _logger.LogInformation("The idle visualization may listen to this computer's sound");
        else if (moved && _capture.IsSupported)
            _logger.LogInformation("The idle visualization no longer listens to this computer's sound");

        Settle();
    }

    /// <summary>The page wants to hear the computer (an idle or card visualization is up and its own
    /// break music isn't playing), or no longer does.</summary>
    public void Listen(bool listen)
    {
        lock (_lock) _wanted = listen;
        Settle();
    }

    /// <summary>A song or a video ad plays: nothing listens during one, whatever the page last asked.</summary>
    public void SongPlaying() => Listen(false);

    /// <summary>The page loaded again or went away: it holds nothing and asks afresh if it wants to.</summary>
    public void PageReset()
    {
        lock (_lock)
        {
            _wanted = false;
            _announced = null;
        }

        Settle();
    }

    /// <summary>A page message for this feed; answers whether it was one.</summary>
    public bool HandlePageMessage(JsonElement root)
    {
        if (!root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
            || type.GetString() != "system-audio-listen")
            return false;

        Listen(root.TryGetProperty("listen", out var listen) && listen.ValueKind == JsonValueKind.True);
        return true;
    }

    /// <summary>Tells the page what it may ask for, whenever that changes and once more after a page
    /// loads (<see cref="PageReset"/>).</summary>
    private void Announce()
    {
        bool available;
        lock (_lock)
        {
            available = AvailableLocked;
            if (_disposed || SendToPage is null || _announced == available) return;
            _announced = available;
        }

        SendToPage?.Invoke(available ? "{\"type\":\"system-audio\",\"available\":true}" : "{\"type\":\"system-audio\",\"available\":false}");
    }

    /// <summary>Starts or stops the capture to match what is asked, then tells the page.</summary>
    private void Settle() => _dispatch(() =>
    {
        bool start, stop;
        lock (_lock)
        {
            var wanted = _wanted && AvailableLocked;
            start = wanted && !_capturing;
            stop = !wanted && _capturing;
        }

        if (start) Start();
        else if (stop) Stop();

        Announce();
    });

    private void Start()
    {
        lock (_chunkLock) _chunker.Reset();

        try
        {
            var device = _capture.Start();
            lock (_lock)
            {
                _capturing = true;
                _deliveredSinceStart = false;
            }

            _logger.LogInformation("Listening to this computer's sound on {Device} for the idle visualization", device);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void Stop()
    {
        lock (_lock) _capturing = false;

        try { _capture.Stop(); }
        catch (Exception ex) { _logger.LogDebug(ex, "Stopping the capture of this computer's sound failed"); }

        _logger.LogInformation("Stopped listening to this computer's sound");
    }

    /// <summary>No sound to hear (no output device, one this screen can't read, a capture that keeps
    /// failing): the page draws its own motion until another device becomes the default.</summary>
    private void Fail(Exception ex)
    {
        bool warn;
        lock (_lock)
        {
            _capturing = false;
            _failed = true;
            warn = !_warned;
            _warned = true;
        }

        if (warn)
            _logger.LogWarning("Could not listen to this computer's sound ({Reason}); the idle visualization moves on its own", ex.Message);
        else
            _logger.LogDebug(ex, "Could not listen to this computer's sound again");
    }

    private void OnDataAvailable(ReadOnlySpan<byte> data, SystemAudioFormat format)
    {
        if (SendToPage is not { } send) return;

        lock (_lock)
        {
            if (!_capturing) return;
            _deliveredSinceStart = true;
        }

        lock (_chunkLock) _chunker.Add(data, format, chunk => send(chunk.ToPageMessage()));
    }

    /// <summary>The device went away mid-capture: listened to again once on whatever is the default now;
    /// a capture that fails again before any sound counts as a failure.</summary>
    private void OnFailed(Exception ex) => _dispatch(() =>
    {
        bool retry;
        lock (_lock)
        {
            if (_disposed || !_capturing) return;
            retry = _deliveredSinceStart;
            _capturing = false;
        }

        if (!retry)
        {
            Fail(ex);
            Announce();
            return;
        }

        _logger.LogInformation("This computer's sound stopped ({Reason}); listening again", ex.Message);
        Start();
        Announce();
    });

    /// <summary>A new default output device: a capture moves to it, and one that had failed is tried again.</summary>
    private void OnDefaultDeviceChanged() => _dispatch(() =>
    {
        bool restart;
        lock (_lock)
        {
            if (_disposed) return;
            _failed = false;
            restart = _capturing;
        }

        if (restart)
        {
            _logger.LogInformation("This computer's default output device changed; listening there instead");
            lock (_lock) _capturing = false;
            Start();
        }
        else
        {
            Settle();
        }

        Announce();
    });

    public void Dispose()
    {
        bool stop;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            stop = _capturing;
            _capturing = false;
        }

        _capture.DataAvailable -= OnDataAvailable;
        _capture.Failed -= OnFailed;
        _capture.DefaultDeviceChanged -= OnDefaultDeviceChanged;

        if (stop) _logger.LogInformation("Stopped listening to this computer's sound");

        try { _capture.Dispose(); }
        catch (Exception ex) { _logger.LogDebug(ex, "Closing the capture of this computer's sound failed"); }
    }

    /// <summary>One work item at a time on the thread pool, in the order asked; a throw is never let out.</summary>
    private Action<Action> SerialQueue()
    {
        var gate = new Lock();
        var tail = Task.CompletedTask;

        return work =>
        {
            lock (gate)
            {
                tail = tail.ContinueWith(_ =>
                {
                    try { work(); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Listening to this computer's sound failed"); }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        };
    }
}
