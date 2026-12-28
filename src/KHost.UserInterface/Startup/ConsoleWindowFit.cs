namespace KHost.UserInterface.Startup;

/// <summary>A window's place and size in Riftway's DIPs, from the primary monitor's top-left.</summary>
internal readonly record struct WindowRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;

    public int Bottom => Top + Height;
}

/// <summary>Where the console window opens and what the window is asked to do once it is up.</summary>
/// <param name="Bounds">The windowed rect to open at.</param>
/// <param name="Maximize">Whether to maximize it once it exists.</param>
internal readonly record struct ConsoleWindowOpening(WindowRect Bounds, bool Maximize);

/// <summary>The rules for where the console window opens: fitted to the screen it lands on, or back where it was left.</summary>
/// <remarks>Pure, so they run without a window or a monitor. Riftway takes window sizes and reports displays in the same
/// DIPs (logical pixels), so a 1080p display at 150% is 1280x720 here, which is why a fixed 1440x900 window hung off it.</remarks>
internal static class ConsoleWindowFit
{
    internal const int DefaultWidth = 1440;
    internal const int DefaultHeight = 900;

    /// <summary>The smallest a window is shrunk to on a screen that is nearly as small, short of the work area itself.</summary>
    private const int SmallestWidth = 800;
    private const int SmallestHeight = 600;

    /// <summary>Smaller than any window a host would leave, and than Windows' minimized rect.</summary>
    private const int SmallestUsableSize = 200;

    /// <summary>Windows parks a minimized window at -32000,-32000. A negative origin is otherwise legitimate: a monitor
    /// to the left of the primary.</summary>
    private const int FurthestPlausibleOrigin = -10000;

    /// <summary>How much of a remembered window must be on a monitor for its title bar to be reachable.</summary>
    private const int ReachableWidth = 120;
    private const int ReachableHeight = 60;

    /// <summary>Where the window opens, given what was stored and the monitors' work areas, primary first.</summary>
    /// <remarks>Nothing stored, or a stored rect with too little of it on any monitor now (a display was unplugged or
    /// the resolution dropped), opens the first-run placement and never maximized: the flag belonged to a monitor that
    /// may not be there. A rect that is on a monitor is kept, pulled wholly inside that monitor's work area.</remarks>
    internal static ConsoleWindowOpening Open(ConsoleWindowPlacement? stored, IReadOnlyList<WindowRect> workAreas)
    {
        if (workAreas.Count == 0)
            return new ConsoleWindowOpening(new WindowRect(0, 0, DefaultWidth, DefaultHeight), false);

        if (stored is not null)
        {
            var remembered = stored.Bounds;
            var work = workAreas.MaxBy(area => VisibleArea(remembered, area));

            if (IsReachableOn(remembered, work))
                return new ConsoleWindowOpening(ClampInto(remembered, work), stored.Maximized);
        }

        return new ConsoleWindowOpening(Centered(workAreas[0]), false);
    }

    /// <summary>Whether a rect is worth remembering: one a host could reach, not a minimized window's.</summary>
    /// <remarks>The move and size events fire as a window minimizes, and Windows reports that as -32000,-32000 at
    /// title-bar size; storing it would bring the console back there, out of reach, on every launch.</remarks>
    internal static bool IsSavable(WindowRect rect)
        => rect.Width >= SmallestUsableSize
            && rect.Height >= SmallestUsableSize
            && rect.Left > FurthestPlausibleOrigin
            && rect.Top > FurthestPlausibleOrigin;

    /// <summary>The default size, or 90% of the work area where that does not fit, centered on the work area.</summary>
    private static WindowRect Centered(WindowRect work)
    {
        var width = Shrunk(DefaultWidth, SmallestWidth, work.Width);
        var height = Shrunk(DefaultHeight, SmallestHeight, work.Height);

        return new WindowRect(
            work.Left + ((work.Width - width) / 2),
            work.Top + ((work.Height - height) / 2),
            width,
            height);
    }

    private static int Shrunk(int wanted, int smallest, int available)
        => wanted <= available ? wanted : Math.Max(Math.Min(smallest, available), available * 9 / 10);

    private static bool IsReachableOn(WindowRect window, WindowRect work)
    {
        var width = Math.Min(window.Right, work.Right) - Math.Max(window.Left, work.Left);
        var height = Math.Min(window.Bottom, work.Bottom) - Math.Max(window.Top, work.Top);

        return width >= Math.Min(ReachableWidth, work.Width) && height >= Math.Min(ReachableHeight, work.Height);
    }

    private static long VisibleArea(WindowRect window, WindowRect work)
    {
        long width = Math.Min(window.Right, work.Right) - Math.Max(window.Left, work.Left);
        long height = Math.Min(window.Bottom, work.Bottom) - Math.Max(window.Top, work.Top);

        return width > 0 && height > 0 ? width * height : 0;
    }

    /// <summary>No larger than the area, and moved the least distance to sit wholly inside it.</summary>
    private static WindowRect ClampInto(WindowRect window, WindowRect area)
    {
        var width = Math.Min(window.Width, area.Width);
        var height = Math.Min(window.Height, area.Height);

        return new WindowRect(
            Math.Clamp(window.Left, area.Left, area.Right - width),
            Math.Clamp(window.Top, area.Top, area.Bottom - height),
            width,
            height);
    }
}
