namespace KHost.LocalScreen.SystemAudio;

/// <summary>How one captured sample is stored.</summary>
internal enum SystemAudioEncoding
{
    Float32 = 0,
    Pcm16 = 1,
    Pcm24 = 2,
    Pcm32 = 3,
}

/// <summary>The layout of what a capture delivers: interleaved frames of <see cref="Channels"/> samples.</summary>
internal readonly record struct SystemAudioFormat(int SampleRate, int Channels, SystemAudioEncoding Encoding)
{
    public int BytesPerSample => Encoding switch
    {
        SystemAudioEncoding.Pcm16 => 2,
        SystemAudioEncoding.Pcm24 => 3,
        _ => 4,
    };

    public int BytesPerFrame => BytesPerSample * Channels;
}

/// <summary>A block of captured frames; the span is only valid during the call.</summary>
internal delegate void SystemAudioDataHandler(ReadOnlySpan<byte> data, SystemAudioFormat format);

/// <summary>What this computer is playing, as it goes to its speakers.</summary>
internal interface ISystemAudioCapture : IDisposable
{
    /// <summary>Whether this computer can be listened to at all.</summary>
    bool IsSupported { get; }

    /// <summary>Starts on the default output device and answers its name. Throws when it cannot.</summary>
    string Start();

    void Stop();

    event SystemAudioDataHandler? DataAvailable;

    /// <summary>The capture ended by itself (the device went away or failed); never raised by <see cref="Stop"/>.</summary>
    event Action<Exception>? Failed;

    /// <summary>Another output device became the default (plugged in, or picked in the sound settings).</summary>
    event Action? DefaultDeviceChanged;
}

/// <summary>A computer whose sound cannot be listened to: anything but Windows, for now.</summary>
internal sealed class UnsupportedSystemAudioCapture : ISystemAudioCapture
{
    public bool IsSupported => false;

    public string Start() => throw new PlatformNotSupportedException("Listening to this computer's sound needs Windows.");

    public void Stop() { }

    public event SystemAudioDataHandler? DataAvailable { add { } remove { } }

    public event Action<Exception>? Failed { add { } remove { } }

    public event Action? DefaultDeviceChanged { add { } remove { } }

    public void Dispose() { }
}

internal static class SystemAudioCaptures
{
    /// <summary>The capture this computer can run.</summary>
    public static ISystemAudioCapture ForThisComputer()
        => OperatingSystem.IsWindows() ? new WasapiSystemAudioCapture() : new UnsupportedSystemAudioCapture();
}
