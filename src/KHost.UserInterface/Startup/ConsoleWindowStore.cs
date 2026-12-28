using System.Text.Json;
using System.Text.Json.Serialization;

namespace KHost.UserInterface.Startup;

/// <summary>Where the console window was last left, so it comes back there.</summary>
/// <remarks>The rect is always the windowed one: maximized is a flag over it, so un-maximizing returns to a window
/// rather than to a copy of the monitor it filled. The flag is stored under its older key, <c>Maximised</c>, so files
/// written before the rename still read.</remarks>
internal sealed record ConsoleWindowPlacement(int Left, int Top, int Width, int Height,
    [property: JsonPropertyName("Maximised")] bool Maximized)
{
    [JsonIgnore]
    public WindowRect Bounds => new(Left, Top, Width, Height);

    internal static ConsoleWindowPlacement Of(WindowRect windowed, bool maximized)
        => new(windowed.Left, windowed.Top, windowed.Width, windowed.Height, maximized);
}

/// <summary>Keeps the console window's placement in <c>cache/console.window.json</c> under the data root.</summary>
/// <remarks>The same shape as the screen's store (<c>KHost.LocalScreen.WindowPlacementStore</c>), which lives in another
/// process and keeps its file per screen id.</remarks>
internal sealed class ConsoleWindowStore : IDisposable
{
    // Long enough that a drag writes once rather than per pixel, short enough that quitting soon after a move
    // rarely beats the write (closing flushes at once).
    private static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(400);

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly ITimer _timer;

    private ConsoleWindowPlacement? _pending;

    public ConsoleWindowStore(string dataRoot, ILogger logger, TimeProvider? time = null)
    {
        _logger = logger;
        _path = Path.Combine(dataRoot, "cache", "console.window.json");
        _timer = (time ?? TimeProvider.System).CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Null when nothing has been stored, or when what was stored cannot be read or reach.</summary>
    public ConsoleWindowPlacement? Read()
    {
        try
        {
            if (!File.Exists(_path))
                return null;

            var placement = JsonSerializer.Deserialize<ConsoleWindowPlacement>(File.ReadAllText(_path));

            if (placement is null || !ConsoleWindowFit.IsSavable(placement.Bounds))
            {
                _logger.LogWarning("Ignoring an unreachable stored console window placement at {Path}; opening at the default instead", _path);
                return null;
            }

            return placement;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the console window placement at {Path}", _path);
            return null;
        }
    }

    /// <summary>Records a placement to be written once the window stops moving.</summary>
    public void Schedule(ConsoleWindowPlacement placement)
    {
        // The one choke point every save passes through: a minimized window reports -32000,-32000, and keeping that
        // costs the window where dropping it costs only a position.
        if (!ConsoleWindowFit.IsSavable(placement.Bounds)) return;

        lock (_gate)
        {
            _pending = placement;
            _timer.Change(WriteDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        // Waits for a write already running, so its warning lands before the shell closes the log.
        _timer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Flush();
    }

    private void Flush()
    {
        ConsoleWindowPlacement? placement;

        lock (_gate)
        {
            placement = _pending;
            _pending = null;
        }

        if (placement is null)
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            // Written whole beside it, then moved over it: quitting or a power cut mid-write leaves the old
            // placement rather than half a file.
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(placement));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            // Losing a window position must never take the console down mid-show.
            _logger.LogWarning(ex, "Could not save the console window placement to {Path}", _path);
        }
    }
}
