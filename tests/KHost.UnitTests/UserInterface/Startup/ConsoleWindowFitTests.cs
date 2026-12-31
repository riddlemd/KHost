using KHost.UserInterface.Startup;

namespace KHost.UnitTests.UserInterface.Startup;

/// <summary>Where the console window opens, in Riftway's DIPs from the primary's top-left.</summary>
public sealed class ConsoleWindowFitTests
{
    // A 1080p monitor at 100%: the taskbar takes 48 off the bottom.
    private static readonly ScreenMonitor Desktop = new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1032));

    // 1080p at 150%: 1280x720 logical, less the taskbar.
    private static readonly ScreenMonitor ScaledLaptop = new(new(0, 0, 1280, 720), new(0, 0, 1280, 672));

    // A second monitor to the right of the primary.
    private static readonly ScreenMonitor Right = new(new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400));

    // A Mac's display: the work area starts under the menu bar.
    private static readonly ScreenMonitor UnderABar = new(new(0, 0, 1470, 956), new(0, 34, 1470, 922));

    [Fact]
    public void Open_NothingStoredOnARoomyScreen_OpensAtTheDefaultSizeCentered()
    {
        var opening = ConsoleWindowFit.Open(null, [Desktop]);

        Assert.Equal(new WindowBounds(240, 66, 1440, 900), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_NothingStoredOnAScreenSmallerThanTheDefault_ShrinksToNinetyPercentAndCenters()
    {
        var opening = ConsoleWindowFit.Open(null, [ScaledLaptop]);

        Assert.Equal(new WindowBounds(64, 34, 1152, 604), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_NothingStoredOnATinyScreen_KeepsASensibleMinimumButStaysInsideTheWorkArea()
    {
        var opening = ConsoleWindowFit.Open(null, [new ScreenMonitor(new(0, 0, 640, 480), new(0, 0, 640, 440))]);

        Assert.Equal(new WindowBounds(0, 0, 640, 440), opening.Bounds);
    }

    [Fact]
    public void Open_NothingStoredWithTheWorkAreaStartingBelowABar_CentersOnTheWorkAreaNotTheMonitor()
    {
        var opening = ConsoleWindowFit.Open(null, [UnderABar]);

        Assert.Equal(new WindowBounds(15, 34 + 11, 1440, 900), opening.Bounds);
    }

    [Fact]
    public void Open_NoMonitorsKnown_OpensAtTheDefaultSizeAndLeavesTheOSToPlaceIt()
    {
        var opening = ConsoleWindowFit.Open(null, []);

        Assert.Equal(1440, opening.Bounds.Width);
        Assert.Equal(900, opening.Bounds.Height);
    }

    [Fact]
    public void Open_StoredRectOnAMonitor_RestoresItExactly()
    {
        var stored = new WindowPlacement(300, 120, 1100, 700, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowBounds(300, 120, 1100, 700), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_StoredMaximized_RestoresTheWindowedRectThenAsksToMaximize()
    {
        var stored = new WindowPlacement(300, 120, 1100, 700, Maximized: true);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowBounds(300, 120, 1100, 700), opening.Bounds);
        Assert.True(opening.Maximize);
    }

    [Fact]
    public void Open_StoredRectOnASecondMonitor_StaysThereWhileItIsConnected()
    {
        var stored = new WindowPlacement(2200, 100, 1200, 800, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop, Right]);

        Assert.Equal(new WindowBounds(2200, 100, 1200, 800), opening.Bounds);
    }

    /// <summary>The second monitor was unplugged: the rect names coordinates that no longer exist.</summary>
    [Fact]
    public void Open_StoredRectOnAMonitorThatIsGone_FallsBackToTheFirstRunPlacement()
    {
        var stored = new WindowPlacement(2200, 100, 1200, 800, Maximized: true);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowBounds(240, 66, 1440, 900), opening.Bounds);
        // Maximized belonged to the monitor that is gone; the fallback is the plain default.
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_StoredRectOnlyJustTouchingAMonitor_CountsAsGone()
    {
        // 20 px of window inside the work area: no title bar to grab.
        var stored = new WindowPlacement(1900, 100, 1200, 800, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowBounds(240, 66, 1440, 900), opening.Bounds);
    }

    [Fact]
    public void Open_StoredRectHangingOffTheEdgeOfAMonitor_IsPulledBackInside()
    {
        var stored = new WindowPlacement(1000, 500, 1200, 800, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowBounds(720, 232, 1200, 800), opening.Bounds);
    }

    /// <summary>Moved from a large display to a smaller one (or the scale changed).</summary>
    [Fact]
    public void Open_StoredRectLargerThanItsWorkArea_ShrinksToFit()
    {
        var stored = new WindowPlacement(0, 0, 1800, 1000, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [ScaledLaptop]);

        Assert.Equal(new WindowBounds(0, 0, 1280, 672), opening.Bounds);
    }

    /// <summary>A monitor left of and above the primary has a negative origin in both axes.</summary>
    [Fact]
    public void Open_StoredRectOnAMonitorLeftOfAndAboveThePrimary_StaysThere()
    {
        var leftAbove = new ScreenMonitor(new(-2560, -400, 2560, 1440), new(-2560, -400, 2560, 1400));
        var stored = new WindowPlacement(-2700, -300, 1200, 800, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop, leftAbove]);

        // Pulled in off its left edge, kept on that monitor.
        Assert.Equal(new WindowBounds(-2560, -300, 1200, 800), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    /// <summary>A menu bar or a top taskbar: the title bar must come out from under it.</summary>
    [Fact]
    public void Open_StoredRectAboveAWorkAreaStartingBelowABar_IsPulledDown()
    {
        var stored = new WindowPlacement(200, 0, 1200, 800, Maximized: false);

        var opening = ConsoleWindowFit.Open(stored, [UnderABar]);

        Assert.Equal(new WindowBounds(200, 34, 1200, 800), opening.Bounds);
    }

    /// <summary>A maximized rect saved by an older build, or a monitor whose scale went up since.</summary>
    [Fact]
    public void Open_StoredMaximizedLargerThanItsMonitor_ShrinksAndStillMaximizes()
    {
        var stored = new WindowPlacement(0, 0, 2400, 1300, Maximized: true);

        var opening = ConsoleWindowFit.Open(stored, [ScaledLaptop]);

        Assert.Equal(new WindowBounds(0, 0, 1280, 672), opening.Bounds);
        Assert.True(opening.Maximize);
    }

    /// <summary>The issue's example: a window left maximized with only a sliver on the right monitor comes back
    /// on the primary at the default, not maximized, since the monitor it filled is mostly gone.</summary>
    [Fact]
    public void Open_StoredMaximizedWithOnlyASliverOnAMonitor_OpensTheDefaultNotMaximized()
    {
        var stored = new WindowPlacement(4400, 100, 1200, 800, Maximized: true);

        var opening = ConsoleWindowFit.Open(stored, [Desktop, Right]);

        Assert.Equal(new WindowBounds(240, 66, 1440, 900), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    /// <summary>119 px across is a sliver; 120 is enough of a title bar to grab.</summary>
    [Theory]
    [InlineData(1801, false)]
    [InlineData(1800, true)]
    public void Open_StoredRectAtTheEdgeOfReach_IsKeptOnlyWithEnoughShowing(int left, bool kept)
    {
        var stored = new WindowPlacement(left, 100, 1200, 800);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(kept ? new WindowBounds(720, 100, 1200, 800) : new WindowBounds(240, 66, 1440, 900), opening.Bounds);
    }

    /// <summary>Only the size that does not fit is cut; a width that fitted is kept.</summary>
    [Fact]
    public void Open_StoredRectTallerThanItsWorkAreaOnly_KeepsItsWidth()
    {
        var stored = new WindowPlacement(100, 0, 1000, 1000);

        var opening = ConsoleWindowFit.Open(stored, [ScaledLaptop]);

        Assert.Equal(new WindowBounds(100, 0, 1000, 672), opening.Bounds);
    }

    /// <summary>The console's policy: the monitor it overlaps most, even when its center is on another (the screen
    /// takes the one under its center; see MonitorSpaceTests).</summary>
    [Fact]
    public void Open_StoredRectCenteredOnOneMonitorButMostlyOnAnother_StaysOnTheOneItOverlapsMost()
    {
        // Center at 1919,1000 is on the desktop; 599x900 of it is on the taller right monitor, 601x532 on the desktop.
        var stored = new WindowPlacement(1319, 500, 1200, 1000);

        var opening = ConsoleWindowFit.Open(stored, [Desktop, Right]);

        Assert.Equal(new WindowBounds(1920, 400, 1200, 1000), opening.Bounds);
    }

    /// <summary>Riftway may list the primary anywhere; it is the one at the origin.</summary>
    [Fact]
    public void Open_NothingStoredWithThePrimaryListedSecond_CentersOnThePrimary()
    {
        var opening = ConsoleWindowFit.Open(null, [Right, Desktop]);

        Assert.Equal(new WindowBounds(240, 66, 1440, 900), opening.Bounds);
    }

    [Fact]
    public void Open_NoMonitorsKnown_UsesWhatWasStoredAsItIs()
    {
        var stored = new WindowPlacement(5000, 100, 1200, 800, Maximized: true);

        var opening = ConsoleWindowFit.Open(stored, []);

        Assert.Equal(new WindowBounds(5000, 100, 1200, 800), opening.Bounds);
        Assert.True(opening.Maximize);
    }

    [Theory]
    [InlineData(300, 120, 1100, 700, true)]
    [InlineData(-1500, 40, 1200, 800, true)]   // on a monitor to the left of the primary
    [InlineData(-32000, -32000, 160, 39, false)] // exactly what Windows reports for a minimized window
    [InlineData(-32000, -32000, 1280, 720, false)]
    [InlineData(80, 80, 160, 39, false)]       // on screen but too small to grab
    public void IsSavable_OnlyARectAHostCouldReach(int left, int top, int width, int height, bool savable)
        => Assert.Equal(savable, MonitorSpace.IsSavable(new WindowBounds(left, top, width, height)));
}
