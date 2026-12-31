using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

/// <summary>Monitors as Riftway reports them: DIPs, top-down from the primary's top-left.</summary>
public class MonitorSpaceTests
{
    // Measured on a 2x Retina laptop (points) with a 1x 1920x1080 display to its right; each work
    // area starts under its own menu bar.
    private static readonly ScreenMonitor Retina = new(new(0, 0, 1470, 956), new(0, 34, 1470, 922));

    private static readonly ScreenMonitor External = new(new(1470, 0, 1920, 1080), new(1470, 31, 1920, 1049));

    private static readonly IReadOnlyList<ScreenMonitor> Monitors = [Retina, External];

    private static readonly WindowBounds Fallback = new(80, 80, 1280, 720);

    [Fact]
    public void MonitorUnder_WindowOnAMonitorAboveThePrimary_FindsThatMonitor()
    {
        var above = new ScreenMonitor(new(0, -1080, 1920, 1080), new(0, -1049, 1920, 1049));

        var monitor = MonitorSpace.MonitorUnder(new WindowBounds(100, -900, 1280, 720), [Retina, above]);

        Assert.Equal(above, monitor);
    }

    [Fact]
    public void MonitorUnder_CenterOffEveryMonitor_TakesTheOneItOverlapsMost()
    {
        // Center below both displays, but most of the window is on the external.
        var monitor = MonitorSpace.MonitorUnder(new WindowBounds(1400, 700, 1000, 900), Monitors);

        Assert.Equal(1470, monitor.Area.Left);
    }

    /// <summary>A center on the seam between two side-by-side monitors is on the one to the right.</summary>
    [Fact]
    public void MonitorUnder_CenterOnTheSharedEdge_IsTheMonitorThatStartsThere()
    {
        // Center x = 1270 + 400 / 2 = 1470, the external's left edge and the primary's right.
        var monitor = MonitorSpace.MonitorUnder(new WindowBounds(1270, 100, 400, 300), Monitors);

        Assert.Equal(1470, monitor.Area.Left);
    }

    [Fact]
    public void Fit_InsideAWorkArea_IsUnchanged()
    {
        var remembered = new WindowBounds(1600, 100, 1280, 720);

        Assert.Equal(remembered, MonitorSpace.Fit(remembered, Monitors, Fallback));
    }

    /// <summary>The projector it was left on is unplugged.</summary>
    [Fact]
    public void Fit_OffEveryMonitor_OpensAtTheDefaultSizeCenteredOnThePrimary()
    {
        var fitted = MonitorSpace.Fit(new WindowBounds(5000, 100, 1600, 900), Monitors, Fallback);

        Assert.Equal(new WindowBounds((1470 - 1280) / 2, 34 + ((922 - 720) / 2), 1280, 720), fitted);
    }

    /// <summary>The maximized rect stored as a window by an older build is larger than the
    /// laptop's work area once the external is gone: only the height that does not fit is cut (it used to
    /// drop to the default size, losing a width that fitted).</summary>
    [Fact]
    public void Fit_LargerThanItsWorkArea_CutsEachSizeToFitOnItsOwn()
    {
        var fitted = MonitorSpace.Fit(new WindowBounds(0, 34, 1470, 1000), Monitors, Fallback);

        Assert.Equal(new WindowBounds(0, 34, 1470, 922), fitted);
    }

    [Fact]
    public void Fit_WiderThanItsWorkAreaOnly_KeepsItsHeight()
    {
        var fitted = MonitorSpace.Fit(new WindowBounds(0, 100, 1400, 700), [Retina], Fallback);

        Assert.Equal(new WindowBounds(0, 100, 1400, 700), fitted);

        var wider = MonitorSpace.Fit(new WindowBounds(0, 100, 2000, 700), [Retina], Fallback);

        Assert.Equal(new WindowBounds(0, 100, 1470, 700), wider);
    }

    /// <summary>A sliver of window on a monitor (it used to count as on it) is a monitor mostly gone.</summary>
    [Theory]
    [InlineData(1351, false)]  // 119 px across on the laptop
    [InlineData(1350, true)]   // 120 px: enough of a title bar to grab
    public void Fit_OnlyASliverOnAMonitor_CountsAsOffEveryMonitor(int left, bool kept)
    {
        var fitted = MonitorSpace.Fit(new WindowBounds(left, 100, 1280, 720), [Retina], Fallback);

        var centered = new WindowBounds((1470 - 1280) / 2, 34 + ((922 - 720) / 2), 1280, 720);
        Assert.Equal(kept ? new WindowBounds(1470 - 1280, 100, 1280, 720) : centered, fitted);
    }

    /// <summary>The screen's policy: the monitor under its center, even when most of it is on another (the console
    /// takes the one it overlaps most; see ConsoleWindowFitTests).</summary>
    [Fact]
    public void Fit_CenteredOnOneMonitorButMostlyOnAnother_StaysOnTheOneUnderItsCenter()
    {
        var desktop = new ScreenMonitor(new(0, 0, 1920, 1080), new(0, 0, 1920, 1032));
        var right = new ScreenMonitor(new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400));

        // Center at 1919,1000 is on the desktop; 599x900 of it is on the taller right monitor, 601x532 on the desktop.
        var fitted = MonitorSpace.Fit(new WindowBounds(1319, 500, 1200, 1000), [desktop, right], Fallback);

        Assert.Equal(new WindowBounds(720, 32, 1200, 1000), fitted);
    }

    [Fact]
    public void Open_StoredMaximizedOnItsMonitor_Maximizes()
    {
        var stored = new WindowPlacement(100, 100, 1280, 720, Maximized: true);

        var opening = MonitorSpace.Open(stored.Bounds, stored, [Retina], Fallback);

        Assert.True(opening.Maximize);
        Assert.Equal(stored.Bounds, opening.Placed);
    }

    /// <summary>The monitor it filled may be gone: it opens as a window at the default, like the console.</summary>
    [Fact]
    public void Open_StoredMaximizedOffEveryMonitor_OpensNotMaximized()
    {
        var stored = new WindowPlacement(5000, 100, 1280, 720, Maximized: true);

        var opening = MonitorSpace.Open(stored.Bounds, stored, [Retina], Fallback);

        Assert.False(opening.Maximize);
        Assert.Equal(new WindowBounds((1470 - 1280) / 2, 34 + ((922 - 720) / 2), 1280, 720), opening.Placed);
    }

    /// <summary>Carried off the primary onto the second monitor, it goes full screen there instead.</summary>
    [Fact]
    public void Open_StoredMaximizedOnThePrimaryWithASecondMonitor_GoesFullScreenOnTheSecondInstead()
    {
        var stored = new WindowPlacement(80, 80, 1280, 720, Maximized: true);

        var opening = MonitorSpace.Open(stored.Bounds, stored, Monitors, Fallback);

        Assert.True(opening.MovedToSecondary);
        Assert.False(opening.Maximize);
        Assert.True(opening.FullScreen);
    }

    [Fact]
    public void Open_StoredFullScreenWithOneMonitor_OpensAsAWindow()
    {
        var stored = new WindowPlacement(80, 80, 1280, 720, FullScreen: true);

        var opening = MonitorSpace.Open(stored.Bounds, stored, [Retina], Fallback);

        Assert.False(opening.FullScreen);
        Assert.False(opening.MovedToSecondary);
    }

    [Fact]
    public void Open_NothingStoredOnTheSecondMonitor_StaysThereAsAWindow()
    {
        var opening = MonitorSpace.Open(new WindowBounds(1600, 100, 1280, 720), null, Monitors, Fallback);

        Assert.Equal(new WindowBounds(1600, 100, 1280, 720), opening.Placed);
        Assert.False(opening.FullScreen);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Fit_PartlyOffTheBottomOfItsMonitor_IsPulledInside()
    {
        var fitted = MonitorSpace.Fit(new WindowBounds(1470, 500, 1920, 1049), Monitors, Fallback);

        Assert.Equal(new WindowBounds(1470, 31, 1920, 1049), fitted);
    }

    [Fact]
    public void Fit_NoMonitorsReported_LeavesTheWindowWhereItWas()
    {
        var remembered = new WindowBounds(5000, 5000, 1280, 720);

        Assert.Equal(remembered, MonitorSpace.Fit(remembered, [], Fallback));
    }

    /// <summary>Alone, a full-screen screen would cover the console the show is driven from.</summary>
    [Theory]
    [InlineData(true, false, 1, false)]
    [InlineData(true, false, 2, true)]
    [InlineData(false, true, 2, true)]
    [InlineData(false, false, 2, false)]
    [InlineData(false, false, 1, false)]
    public void LaunchesFullScreen_DependsOnASecondMonitor(bool remembered, bool moved, int monitors, bool expected)
        => Assert.Equal(expected, MonitorSpace.LaunchesFullScreen(remembered, moved, monitors));

    [Fact]
    public void OntoSecondary_OnThePrimary_CentersItOnTheOtherMonitorAtItsOwnSize()
    {
        var placed = MonitorSpace.OntoSecondary(new WindowBounds(80, 80, 1280, 720), Monitors);

        Assert.Equal(new WindowBounds(1470 + ((1920 - 1280) / 2), 31 + ((1049 - 720) / 2), 1280, 720), placed);
    }

    [Fact]
    public void OntoSecondary_AlreadyOnTheOtherMonitor_IsUnchanged()
    {
        var window = new WindowBounds(1600, 100, 1280, 720);

        Assert.Equal(window, MonitorSpace.OntoSecondary(window, Monitors));
    }

    [Fact]
    public void OntoSecondary_OnlyOneMonitor_IsUnchanged()
    {
        var window = new WindowBounds(80, 80, 1280, 720);

        Assert.Equal(window, MonitorSpace.OntoSecondary(window, [Retina]));
    }

    [Fact]
    public void OntoSecondary_PrimaryListedSecond_StillMovesOffThePrimary()
    {
        var placed = MonitorSpace.OntoSecondary(new WindowBounds(80, 80, 1280, 720), [External, Retina]);

        Assert.Equal(1470 + ((1920 - 1280) / 2), placed.Left);
    }

    [Fact]
    public void OntoSecondary_LargerThanTheOtherWorkArea_IsShrunkInsideIt()
    {
        var placed = MonitorSpace.OntoSecondary(new WindowBounds(0, 0, 2000, 1200), Monitors);

        Assert.Equal(new WindowBounds(1470, 31, 1920, 1049), placed);
    }

    [Theory]
    [InlineData(-50, 10, 100, 100, 0, 10, 100, 100)]
    [InlineData(950, 10, 100, 100, 900, 10, 100, 100)]
    [InlineData(10, -50, 100, 100, 10, 0, 100, 100)]
    [InlineData(10, 950, 100, 100, 10, 500, 100, 100)]
    [InlineData(10, 10, 2000, 100, 0, 10, 1000, 100)]
    [InlineData(10, 10, 100, 2000, 10, 0, 100, 600)]
    public void ClampInto_AnyRect_EndsWhollyInsideTheArea(
        int x, int y, int w, int h, int left, int top, int width, int height)
        => Assert.Equal(
            new WindowBounds(left, top, width, height),
            MonitorSpace.ClampInto(new WindowBounds(x, y, w, h), new WindowBounds(0, 0, 1000, 600)));
}
