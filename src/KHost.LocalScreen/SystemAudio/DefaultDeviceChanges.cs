namespace KHost.LocalScreen.SystemAudio;

/// <summary>Turns Windows' default-device notifications into one per new default output device.</summary>
/// <remarks>Windows tells of a change once per role the device takes, and Sound settings sets the
/// console and multimedia roles together, so one switch arrives as two or three notifications. Loopback
/// follows the console/multimedia default, so a communications-only change (a headset for calls) and a
/// microphone change are not one. Plain values, not NAudio's Windows-only enums, so it is tested anywhere.</remarks>
internal sealed class DefaultDeviceChanges
{
    private readonly Lock _lock = new();
    private bool _known;
    private string? _current;

    /// <summary>Whether this notification names a default output device other than the last one told of.
    /// <paramref name="output"/>: an output (not a recording) device; <paramref name="communications"/>:
    /// the notification is for the communications role. A null id means no output device is left.</summary>
    public bool IsNew(bool output, bool communications, string? deviceId)
    {
        if (!output || communications) return false;

        lock (_lock)
        {
            if (_known && string.Equals(_current, deviceId, StringComparison.OrdinalIgnoreCase)) return false;

            (_known, _current) = (true, deviceId);
            return true;
        }
    }
}
