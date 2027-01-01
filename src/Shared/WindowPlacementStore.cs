using System.Text.Json;
using Microsoft.Extensions.Logging;

// Linked into both executables: the console keeps one file under the data root, each screen its own beside it.
#if KHOST_LOCALSCREEN
namespace KHost.LocalScreen;
#else
namespace KHost.UserInterface.Startup;
#endif

/// <summary>Keeps a window's placement in a file on the machine the window is on, written once it stops moving.</summary>
/// <remarks>Saved as the window moves, not only on the way out: a screen that won't close when the host asks is killed,
/// a crash runs no exit handler, and quitting soon after a move should still find it.</remarks>
internal sealed class WindowPlacementStore : IDisposable
{
    // Long enough that a drag writes once rather than per pixel, short enough that quitting or a kill soon after a
    // move rarely beats the write (disposing flushes at once).
    private static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(400);

    private readonly string _path;
    private readonly string _window;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly ITimer _timer;

    private WindowPlacement? _pending;

    /// <param name="path">The file it keeps.</param>
    /// <param name="window">Which window, as the log names it ("console window", "screen window").</param>
    public WindowPlacementStore(string path, string window, ILogger logger, TimeProvider? time = null)
    {
        _path = path;
        _window = window;
        _logger = logger;
        _timer = (time ?? TimeProvider.System).CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The console window's store: <c>cache/console.window.json</c> under the data root.</summary>
    internal static WindowPlacementStore ForConsole(string dataRoot, ILogger logger, TimeProvider? time = null)
        => new(Path.Combine(dataRoot, "cache", "console.window.json"), "console window", logger, time);

    /// <summary>A screen's store: one file per screen id under <c>cache/screens</c>, so two screens on one machine
    /// each keep their own window.</summary>
    internal static WindowPlacementStore ForScreen(string screenId, string dataRoot, ILogger logger, TimeProvider? time = null)
        => new(Path.Combine(dataRoot, "cache", "screens", $"{SafeFileName(screenId)}.window.json"), "screen window", logger, time);

    /// <summary>Null when nothing has been stored, or when what was stored cannot be read or reached.</summary>
    public WindowPlacement? Read()
    {
        try
        {
            if (!File.Exists(_path))
                return null;

            var placement = JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(_path));

            // Treated as nothing stored, so the window opens at its default instead. One that was stored before the
            // save check existed is recovered the first time it is read.
            if (placement is null || !MonitorSpace.IsSavable(placement.Bounds))
            {
                _logger.LogWarning("Ignoring an unreachable stored {Window} placement at {Path}; opening at the default instead", _window, _path);
                return null;
            }

            return placement;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the {Window} placement at {Path}", _window, _path);
            return null;
        }
    }

    /// <summary>Records a placement to be written once the window stops moving.</summary>
    public void Schedule(WindowPlacement placement)
    {
        // The one choke point every save passes through: a minimized window reports -32000,-32000 at title-bar size,
        // and keeping that costs the window where dropping it costs only a position.
        if (!MonitorSpace.IsSavable(placement.Bounds)) return;

        lock (_gate)
        {
            _pending = placement;
            _timer.Change(WriteDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        // Waits for a write already running, so its warning lands before the process closes the log.
        _timer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Flush();
    }

    /// <summary>A screen id is a host's free text: "Screen 1", or anything a host typed.</summary>
    internal static string SafeFileName(string screenId)
    {
        var safe = screenId.Trim();

        foreach (var invalid in Path.GetInvalidFileNameChars())
            safe = safe.Replace(invalid, '_');

        return string.IsNullOrEmpty(safe) ? "screen" : safe;
    }

    private void Flush()
    {
        WindowPlacement? placement;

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

            // Written whole beside it, then moved over it: a kill or a power cut mid-write leaves the old placement
            // rather than half a file.
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(placement));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            // Losing a window position must never take the console or a screen down mid-show.
            _logger.LogWarning(ex, "Could not save the {Window} placement to {Path}", _window, _path);
        }
    }
}
