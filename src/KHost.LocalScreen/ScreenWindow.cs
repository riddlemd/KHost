using Riftway;

namespace KHost.LocalScreen;

/// <summary>What the window controls drive, so its rules run without a native window.</summary>
internal interface IScreenWindow
{
    WindowBounds Bounds { get; }

    /// <summary>The usable area of the monitor the window is on: the menu bar and taskbar excluded.</summary>
    WindowBounds WorkArea { get; }

    void SetBounds(WindowBounds bounds);

    void SetLocation(int left, int top);

    void Minimize();

    void Close();
}

/// <summary>The screen's own opening policy, on top of the rules both windows share (src/Shared/WindowPlacement.cs).</summary>
/// <remarks>Where it differs from the console's on purpose: it picks the monitor under its center before the one it
/// overlaps most (it stays on the television), opens at 1280x720 centered on the primary off every monitor, moves off
/// the primary onto a second monitor, goes full screen only with one, and is fitted once its window exists (the console
/// is fitted before its window is made).</remarks>
internal static partial class MonitorSpace
{
    /// <summary>Where a remembered window should open on the monitors there are now.</summary>
    /// <remarks>A remembered rect can be perfectly sensible and still land nowhere: a venue runs the
    /// screen on a projector, unplugs it, and the next launch restores onto coordinates that no
    /// longer exist. With too little of it on every monitor to grab, it opens at <paramref name="fallback"/>'s size,
    /// centered on the primary. Otherwise it stays on the monitor under its center (else the one it overlaps most),
    /// each size cut to that work area on its own, pulled wholly inside so no corner is out of reach.</remarks>
    internal static WindowBounds Fit(WindowBounds remembered, IReadOnlyList<ScreenMonitor> monitors, WindowBounds fallback)
    {
        if (monitors.Count == 0) return remembered;

        if (FitOnto(remembered, monitors, MonitorUnder) is { } fitted) return fitted;

        var work = Primary(monitors).WorkArea;
        return ClampInto(CenteredOn(fallback.Width, fallback.Height, work), work);
    }

    /// <summary>How the screen opens, from where its window was made and what was stored.</summary>
    /// <param name="current">The window as made: at the stored rect, else at <paramref name="fallback"/>.</param>
    /// <remarks>Maximized is dropped when the stored rect was on no monitor now (the monitor it filled may be gone) and
    /// when the window was carried onto a second monitor (it goes full screen there).</remarks>
    internal static ScreenOpening Open(WindowBounds current, WindowPlacement? stored, IReadOnlyList<ScreenMonitor> monitors, WindowBounds fallback)
    {
        var onAMonitor = monitors.Count == 0 || monitors.Any(m => IsReachableOn(current, m.WorkArea));
        var fitted = Fit(current, monitors, fallback);
        var placed = OntoSecondary(fitted, monitors);
        var moved = placed != fitted;

        return new ScreenOpening(
            fitted,
            placed,
            Maximize: stored?.Maximized == true && onAMonitor && !moved,
            FullScreen: LaunchesFullScreen(stored?.FullScreen == true, moved, monitors.Count));
    }

    /// <summary>Whether a launching window goes full screen.</summary>
    /// <remarks>Only with a second monitor: alone, the screen would cover the console the host drives
    /// the show from, so it opens as a window whatever it was left as.</remarks>
    internal static bool LaunchesFullScreen(bool rememberedFullScreen, bool movedToSecondary, int monitorCount)
        => monitorCount > 1 && (rememberedFullScreen || movedToSecondary);

    /// <summary>Where a launching window goes when there is a monitor besides the primary.</summary>
    /// <remarks>The primary carries the console, so a window on it moves to the first other monitor
    /// listed, keeping its size, centered and inside that work area. A window already on another
    /// monitor stays, so a venue with three displays keeps the one it chose.</remarks>
    internal static WindowBounds OntoSecondary(WindowBounds window, IReadOnlyList<ScreenMonitor> monitors)
    {
        if (monitors.Count < 2) return window;

        var primary = Primary(monitors);
        if (MonitorUnder(window, monitors) != primary) return window;

        var work = monitors.First(m => m != primary).WorkArea;
        return ClampInto(CenteredOn(window.Width, window.Height, work), work);
    }
}

/// <summary>Where the screen window opens.</summary>
/// <param name="Fitted">The stored rect on the monitors there are now.</param>
/// <param name="Placed">Where the window goes: <paramref name="Fitted"/>, or on a second monitor.</param>
internal readonly record struct ScreenOpening(WindowBounds Fitted, WindowBounds Placed, bool Maximize, bool FullScreen)
{
    public bool MovedToSecondary => Placed != Fitted;
}

/// <remarks>Riftway reports windows and displays alike in DIPs from the primary's top-left, so its
/// rects are window space as they come.</remarks>
internal sealed class RiftwayScreenWindow(BrowserWindow window) : IScreenWindow
{
    public WindowBounds Bounds => ToBounds(window.GetBounds());

    public WindowBounds WorkArea => MonitorSpace.MonitorUnder(Bounds, Monitors).WorkArea;

    public bool IsMinimized => window.IsMinimized;

    public IReadOnlyList<ScreenMonitor> Monitors
        => [.. Screen.GetAllDisplays().Select(d => new ScreenMonitor(ToBounds(d.Bounds), ToBounds(d.WorkArea)))];

    public void SetBounds(WindowBounds bounds)
        => window.SetBounds(new Rectangle(bounds.Left, bounds.Top, bounds.Width, bounds.Height));

    public void SetLocation(int left, int top) => window.SetPosition(left, top);

    public void Minimize() => window.Minimize();

    // The same exit the OS close button takes: the last window closing ends RiftwayApp.Run.
    public void Close() => window.Close();

    private static WindowBounds ToBounds(Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
}
