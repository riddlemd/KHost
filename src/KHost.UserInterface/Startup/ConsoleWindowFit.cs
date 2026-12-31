namespace KHost.UserInterface.Startup;

/// <summary>Where the console window opens and what the window is asked to do once it is up.</summary>
/// <param name="Bounds">The windowed rect to open at.</param>
/// <param name="Maximize">Whether to maximize it once it exists.</param>
internal readonly record struct ConsoleWindowOpening(WindowBounds Bounds, bool Maximize);

/// <summary>The console's own opening policy, on top of the rules both windows share (src/Shared/WindowPlacement.cs).</summary>
/// <remarks>Pure, so it runs without a window or a monitor. Riftway takes window sizes and reports displays in the same
/// DIPs (logical pixels), so a 1080p display at 150% is 1280x720 here, which is why a fixed 1440x900 window hung off it.
/// Where it differs from the screen's on purpose: it stays on the monitor it overlaps most (the screen prefers the one
/// under its center), opens at 1440x900 (or 90% of a smaller work area) centered on the primary off every monitor, and is
/// fitted before its window is made.</remarks>
internal static class ConsoleWindowFit
{
    internal const int DefaultWidth = 1440;
    internal const int DefaultHeight = 900;

    /// <summary>The smallest a window is shrunk to on a screen that is nearly as small, short of the work area itself.</summary>
    private const int SmallestWidth = 800;
    private const int SmallestHeight = 600;

    /// <summary>Where the window opens, given what was stored and the monitors there are now.</summary>
    /// <remarks>Nothing stored, or a stored rect with too little of it on any monitor now (a display was unplugged or
    /// the resolution dropped), opens the first-run placement on the primary and never maximized: the flag belonged to
    /// a monitor that may not be there. A rect that is on a monitor is kept, pulled wholly inside that monitor's work
    /// area. With no monitors to read, what was stored is used as it is.</remarks>
    internal static ConsoleWindowOpening Open(WindowPlacement? stored, IReadOnlyList<ScreenMonitor> monitors)
    {
        if (monitors.Count == 0)
        {
            return stored is null
                ? new ConsoleWindowOpening(new WindowBounds(0, 0, DefaultWidth, DefaultHeight), false)
                : new ConsoleWindowOpening(stored.Bounds, stored.Maximized);
        }

        if (stored is not null && MonitorSpace.FitOnto(stored.Bounds, monitors, MonitorSpace.MostOverlapped) is { } fitted)
            return new ConsoleWindowOpening(fitted, stored.Maximized);

        return new ConsoleWindowOpening(Centered(MonitorSpace.Primary(monitors).WorkArea), false);
    }

    /// <summary>The default size, or 90% of the work area where that does not fit, centered on the work area.</summary>
    private static WindowBounds Centered(WindowBounds work)
        => MonitorSpace.CenteredOn(
            Shrunk(DefaultWidth, SmallestWidth, work.Width),
            Shrunk(DefaultHeight, SmallestHeight, work.Height),
            work);

    private static int Shrunk(int wanted, int smallest, int available)
        => wanted <= available ? wanted : Math.Max(Math.Min(smallest, available), available * 9 / 10);
}
