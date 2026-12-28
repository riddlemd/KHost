using KHost.LocalScreen.SystemAudio;

namespace KHost.UnitTests.LocalScreen.SystemAudio;

/// <summary>A capture driven by hand: what was started and stopped, and data, failures and device
/// changes raised when a test says so.</summary>
internal sealed class FakeSystemAudioCapture : ISystemAudioCapture
{
    public bool IsSupported { get; init; } = true;

    public string Device { get; set; } = "Speakers (Test)";

    /// <summary>Thrown by the next starts until cleared.</summary>
    public Exception? StartFailure { get; set; }

    public int Starts { get; private set; }

    public int Stops { get; private set; }

    public bool Running { get; private set; }

    public bool Disposed { get; private set; }

    public event SystemAudioDataHandler? DataAvailable;

    public event Action<Exception>? Failed;

    public event Action? DefaultDeviceChanged;

    public string Start()
    {
        Starts++;
        if (StartFailure is { } failure) throw failure;

        Running = true;
        return Device;
    }

    public void Stop()
    {
        Stops++;
        Running = false;
    }

    public void Deliver(byte[] data, SystemAudioFormat format) => DataAvailable?.Invoke(data, format);

    public void Fail(Exception failure)
    {
        Running = false;
        Failed?.Invoke(failure);
    }

    public void ChangeDefaultDevice() => DefaultDeviceChanged?.Invoke();

    public void Dispose() => Disposed = true;
}
