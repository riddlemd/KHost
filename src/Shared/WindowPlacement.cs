using System.Text.Json.Serialization;

// Linked into both executables, so the console window and the screen window keep one set of rules for where a
// remembered window opens. Each window's own opening policy (its default size, which monitor it prefers, what it
// does off every monitor) stays with it: ConsoleWindowFit in the console, MonitorSpace's other half in ScreenWindow.cs.
// The namespace differs so the test assembly, which sees both copies, can name each without an ambiguity error.
#if KHOST_LOCALSCREEN
namespace KHost.LocalScreen;
#else
namespace KHost.UserInterface.Startup;
#endif

/// <summary>A window's place and size in Riftway's DIPs, from the primary monitor's top-left.</summary>
internal readonly record struct WindowBounds(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;

    public int Bottom => Top + Height;
}

/// <summary>One monitor, in the same space a window is placed in.</summary>
/// <param name="WorkArea">The menu bar, dock and taskbar excluded.</param>
internal readonly record struct ScreenMonitor(WindowBounds Area, WindowBounds WorkArea);

// MIGRATION: stored key Maximised (every KHost through 2.7, also written so an older KHost still reads the file) -> Maximized;
//   remove when no supported update path starts before 2.8.0, then rename the key
/// <summary>Where a window was last left, so it comes back there.</summary>
/// <remarks>The rect is always the windowed one. Maximized and full screen are flags over it, not the monitor's own
/// bounds: a window may come back on a different monitor, and un-maximizing has to return to a window rather than to a
/// copy of the last monitor it filled. The maximized flag is stored under its older key, <c>Maximised</c>, so files
/// written before the rename still read. A file without <c>FullScreen</c> (the console's, before the two windows
/// shared this record) reads as not full screen.</remarks>
internal sealed record WindowPlacement(int Left, int Top, int Width, int Height, bool FullScreen = false,
    [property: JsonPropertyName("Maximised")] bool Maximized = false)
{
    [JsonIgnore]
    public WindowBounds Bounds => new(Left, Top, Width, Height);

    internal static WindowPlacement Of(WindowBounds windowed, bool fullScreen = false, bool maximized = false)
        => new(windowed.Left, windowed.Top, windowed.Width, windowed.Height, fullScreen, maximized);

    /// <summary>What to remember of the window as it is now; null when nothing should be.</summary>
    /// <param name="current">The window's bounds as the window system reports them.</param>
    /// <param name="maximizedRestore">The rect un-maximizing returns to.</param>
    /// <param name="fullScreenRestore">The rect leaving full screen returns to (the maximized one when full screen
    /// was entered from maximized); null for a window that does not remember full screen, so nothing is recorded
    /// while it is full screen.</param>
    /// <remarks>Nothing is recorded while minimized: Windows parks a minimized window at -32000,-32000 at title-bar
    /// size, and keeping that would bring the window back there, out of reach.</remarks>
    internal static WindowPlacement? Capture(WindowBounds current, bool minimized, bool maximized, WindowBounds maximizedRestore,
        bool fullScreen, WindowBounds? fullScreenRestore)
    {
        if (minimized) return null;
        if (fullScreen && fullScreenRestore is null) return null;

        var windowed = maximized ? maximizedRestore : fullScreen ? fullScreenRestore!.Value : current;
        return Of(windowed, fullScreen, maximized);
    }
}

/// <summary>The rect a maximized window goes back to, kept from the window's own events.</summary>
/// <remarks>Outside Windows, Riftway's <c>GetNormalBounds</c> is its own copy of the last bounds it saw while the
/// window was not maximized, and the window system can report the maximized frame a moment before it says the window
/// is maximized (Riftway polls that state every 250 ms on macOS). That frame then reads as the normal one, so the window
/// remembered maximized came back nearly as large as the monitor once un-maximized. So a windowed rect counts only once
/// it has held still for <see cref="SettleTime"/>; the frames of a maximize never do. Windows reports the restored rect
/// itself (<c>GetWindowPlacement</c>), which is passed in as trusted.</remarks>
internal sealed class NormalBoundsMemory(WindowBounds opening, TimeProvider time)
{
    /// <summary>Longer than a maximize takes to be reported, shorter than a window is left before it is maximized.</summary>
    internal static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();

    private WindowBounds _settled = opening;
    private WindowBounds? _latest;
    private long _latestAt;

    /// <summary>The window is neither maximized, minimized nor full screen, at <paramref name="bounds"/>.</summary>
    public void Windowed(WindowBounds bounds)
    {
        if (!MonitorSpace.IsSavable(bounds)) return;

        lock (_gate)
        {
            if (_latest == bounds) return;

            Settle();
            _latest = bounds;
            _latestAt = time.GetTimestamp();
        }
    }

    /// <summary>The rect to remember for the window while it is maximized.</summary>
    /// <param name="trusted">The restored rect as the window system itself keeps it, where that can be relied on.</param>
    public WindowBounds ForMaximized(WindowBounds? trusted = null)
    {
        lock (_gate)
        {
            if (trusted is { } reported && MonitorSpace.IsSavable(reported))
            {
                _settled = reported;
                _latest = null;
                return reported;
            }

            // A rect seen too briefly before the maximize was one of its own frames.
            Settle();
            _latest = null;
            return _settled;
        }
    }

    private void Settle()
    {
        if (_latest is { } latest && time.GetElapsedTime(_latestAt) >= SettleTime)
            _settled = latest;
    }
}

/// <summary>The rules that place a window on the monitors, all in Riftway's DIPs from the primary's top-left.</summary>
/// <remarks>Both windows' rules: whether a remembered window is on a monitor, how it is pulled inside one, which
/// monitor is the primary, and what is worth remembering. Each window picks its monitor and its default itself.</remarks>
internal static partial class MonitorSpace
{
    /// <summary>How much of a remembered window must be on a monitor for its title bar to be reachable.</summary>
    internal const int ReachableWidth = 120;
    internal const int ReachableHeight = 60;

    /// <summary>Smaller than any window a host would leave, and than Windows' minimized rect.</summary>
    private const int SmallestUsableSize = 200;

    /// <summary>Windows parks a minimized window at -32000,-32000. A negative origin is otherwise legitimate: a monitor
    /// to the left of or above the primary.</summary>
    private const int FurthestPlausibleOrigin = -10000;

    /// <summary>Whether a rect is worth remembering: one a host could reach, not a minimized window's.</summary>
    /// <remarks>The move and size events fire as a window minimizes, and Windows reports that as -32000,-32000 at
    /// title-bar size; storing it would bring the window back there, out of reach, on every launch.</remarks>
    internal static bool IsSavable(WindowBounds rect)
        => rect.Width >= SmallestUsableSize
            && rect.Height >= SmallestUsableSize
            && rect.Left > FurthestPlausibleOrigin
            && rect.Top > FurthestPlausibleOrigin;

    /// <summary>Whether enough of the window is inside a work area to grab its title bar: a sliver is a monitor mostly
    /// gone (unplugged, or its resolution dropped).</summary>
    internal static bool IsReachableOn(WindowBounds window, WindowBounds work)
    {
        var width = Math.Min(window.Right, work.Right) - Math.Max(window.Left, work.Left);
        var height = Math.Min(window.Bottom, work.Bottom) - Math.Max(window.Top, work.Top);

        return width >= Math.Min(ReachableWidth, work.Width) && height >= Math.Min(ReachableHeight, work.Height);
    }

    /// <summary>The remembered rect on the monitor <paramref name="pick"/> chooses among those it is reachable on,
    /// pulled wholly inside that monitor's work area; null when it is reachable on none.</summary>
    internal static WindowBounds? FitOnto(
        WindowBounds remembered, IReadOnlyList<ScreenMonitor> monitors,
        Func<WindowBounds, IReadOnlyList<ScreenMonitor>, ScreenMonitor> pick)
    {
        var reachable = monitors.Where(m => IsReachableOn(remembered, m.WorkArea)).ToList();
        return reachable.Count == 0 ? null : ClampInto(remembered, pick(remembered, reachable).WorkArea);
    }

    /// <summary>The monitor whose work area holds the most of the window, else the first.</summary>
    internal static ScreenMonitor MostOverlapped(WindowBounds window, IReadOnlyList<ScreenMonitor> monitors)
        => monitors.MaxBy(m => Overlap(window, m.WorkArea));

    /// <summary>The monitor under the window's center, else the one it overlaps most, else the first.</summary>
    /// <remarks>A venue drives the console on one display and the screen on a television; taking
    /// the first monitor would drag the screen off the television and onto the console mid-show.
    /// </remarks>
    internal static ScreenMonitor MonitorUnder(WindowBounds window, IReadOnlyList<ScreenMonitor> monitors)
    {
        var centerX = window.Left + (window.Width / 2);
        var centerY = window.Top + (window.Height / 2);

        foreach (var monitor in monitors)
        {
            var a = monitor.Area;
            if (centerX >= a.Left && centerX < a.Right && centerY >= a.Top && centerY < a.Bottom)
                return monitor;
        }

        return MostOverlapped(window, monitors);
    }

    /// <summary>The primary monitor: the one at the origin, where both windows open with nowhere else to go.</summary>
    /// <remarks>Riftway reports every display from the primary's top-left, so the primary sits at 0,0 on every OS,
    /// wherever the OS lists it. A list with nothing at the origin takes its first.</remarks>
    internal static ScreenMonitor Primary(IReadOnlyList<ScreenMonitor> monitors)
        => monitors.FirstOrDefault(m => m.Area.Left == 0 && m.Area.Top == 0, monitors[0]);

    /// <summary>A window of the given size centered on the area (not clamped: it may be larger).</summary>
    internal static WindowBounds CenteredOn(int width, int height, WindowBounds area)
        => new(area.Left + ((area.Width - width) / 2), area.Top + ((area.Height - height) / 2), width, height);

    /// <summary>No larger than the area, each size on its own, and moved the least distance to sit wholly inside it.</summary>
    internal static WindowBounds ClampInto(WindowBounds bounds, WindowBounds area)
    {
        var width = Math.Min(bounds.Width, area.Width);
        var height = Math.Min(bounds.Height, area.Height);

        return new WindowBounds(
            Math.Clamp(bounds.Left, area.Left, area.Right - width),
            Math.Clamp(bounds.Top, area.Top, area.Bottom - height),
            width,
            height);
    }

    private static long Overlap(WindowBounds a, WindowBounds b)
    {
        long w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        long h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return w > 0 && h > 0 ? w * h : 0;
    }
}
