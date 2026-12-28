using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace KHost.LocalScreen.SystemAudio;

/// <summary>Listens to the default output device through WASAPI loopback: what the speakers play,
/// whichever app plays it.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WasapiSystemAudioCapture : ISystemAudioCapture
{
    private readonly Lock _lock = new();
    private readonly MMDeviceEnumerator _devices = new();
    private readonly MMDeviceNotificationClient? _notifications;
    private readonly DefaultDeviceChanges _defaultChanges = new();

    private WasapiRecorder? _recorder;
    private CaptureDataAvailableHandler? _onData;
    private bool _disposed;

    public WasapiSystemAudioCapture()
    {
        try
        {
            // Raised on the audio service's own thread, which must not be held: handlers only queue work.
            _notifications = _devices.CreateNotificationClient(useSynchronizationContext: false);
            _notifications.DefaultDeviceChanged += OnDefaultDeviceChanged;
        }
        catch
        {
            // Without device notifications a capture still runs; it just doesn't follow a new default device.
            _notifications = null;
        }
    }

    public bool IsSupported => true;

    public event SystemAudioDataHandler? DataAvailable;

    public event Action<Exception>? Failed;

    public event Action? DefaultDeviceChanged;

    public string Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLocked();

            // No device named: loopback opens whatever is the default output device now.
            var recorder = new WasapiRecorderBuilder().WithLoopbackCapture().WithSharedMode().Build();
            CaptureDataAvailableHandler? onData = null;

            try
            {
                var format = SystemAudioFormats.From(recorder.WaveFormat);
                onData = (buffer, flags, _, _) =>
                {
                    // A silent packet's bytes are undefined; skipped, the page hears silence anyway.
                    if (ReferenceEquals(_recorder, recorder) && !flags.HasFlag(AudioClientBufferFlags.Silent))
                        DataAvailable?.Invoke(buffer, format);
                };
                recorder.DataAvailable += onData;
                recorder.RecordingStopped += OnRecordingStopped;
                (_recorder, _onData) = (recorder, onData);
                recorder.StartRecording();
                return recorder.DeviceFriendlyName ?? "the default output device";
            }
            catch
            {
                (_recorder, _onData) = (null, null);
                if (onData is not null) recorder.DataAvailable -= onData;
                recorder.RecordingStopped -= OnRecordingStopped;
                recorder.Dispose();
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_lock) StopLocked();
    }

    private void StopLocked()
    {
        if (Interlocked.Exchange(ref _recorder, null) is not { } recorder) return;

        Detach(recorder, Interlocked.Exchange(ref _onData, null));
        recorder.Dispose();
    }

    private void Detach(WasapiRecorder recorder, CaptureDataAvailableHandler? onData)
    {
        if (onData is not null) recorder.DataAvailable -= onData;
        recorder.RecordingStopped -= OnRecordingStopped;
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not { } failure) return;

        // No lock: Stop holds it while Dispose waits for this very thread.
        if (sender is not WasapiRecorder recorder || Interlocked.CompareExchange(ref _recorder, null, recorder) != recorder)
            return;

        Detach(recorder, Interlocked.Exchange(ref _onData, null));
        // Not on this thread either: Dispose waits for the capture's own thread.
        ThreadPool.QueueUserWorkItem(_ => recorder.Dispose());

        Failed?.Invoke(failure);
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        // Once per new device, not once per role it takes (one switch in Sound settings sends several).
        if (_defaultChanges.IsNew(e.Flow == DataFlow.Render, e.Role == Role.Communications, e.DeviceId))
            DefaultDeviceChanged?.Invoke();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
        }

        _notifications?.Dispose();
        _devices.Dispose();
    }
}
