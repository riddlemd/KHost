using KHost.UserInterface.Startup;

namespace KHost.UnitTests.UserInterface.Startup;

/// <summary>Where the console window opens, in Riftway's DIPs from the primary's top-left.</summary>
public sealed class ConsoleWindowFitTests
{
    // A 1080p monitor at 100%: the taskbar takes 48 off the bottom.
    private static readonly WindowRect Desktop = new(0, 0, 1920, 1032);

    // 1080p at 150%: 1280x720 logical, less the taskbar.
    private static readonly WindowRect ScaledLaptop = new(0, 0, 1280, 672);

    // A second monitor to the right of the primary.
    private static readonly WindowRect Right = new(1920, 0, 2560, 1400);

    [Fact]
    public void Open_NothingStoredOnARoomyScreen_OpensAtTheDefaultSizeCentered()
    {
        var opening = ConsoleWindowFit.Open(null, [Desktop]);

        Assert.Equal(new WindowRect(240, 66, 1440, 900), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_NothingStoredOnAScreenSmallerThanTheDefault_ShrinksToNinetyPercentAndCenters()
    {
        var opening = ConsoleWindowFit.Open(null, [ScaledLaptop]);

        Assert.Equal(new WindowRect(64, 34, 1152, 604), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_NothingStoredOnATinyScreen_KeepsASensibleMinimumButStaysInsideTheWorkArea()
    {
        var opening = ConsoleWindowFit.Open(null, [new WindowRect(0, 0, 640, 440)]);

        Assert.Equal(new WindowRect(0, 0, 640, 440), opening.Bounds);
    }

    [Fact]
    public void Open_NothingStoredWithTheWorkAreaStartingBelowABar_CentersOnTheWorkAreaNotTheMonitor()
    {
        var opening = ConsoleWindowFit.Open(null, [new WindowRect(0, 34, 1470, 922)]);

        Assert.Equal(new WindowRect(15, 34 + 11, 1440, 900), opening.Bounds);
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
        var stored = new ConsoleWindowPlacement(300, 120, 1100, 700, false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowRect(300, 120, 1100, 700), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_StoredMaximized_RestoresTheWindowedRectThenAsksToMaximize()
    {
        var stored = new ConsoleWindowPlacement(300, 120, 1100, 700, true);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowRect(300, 120, 1100, 700), opening.Bounds);
        Assert.True(opening.Maximize);
    }

    [Fact]
    public void Open_StoredRectOnASecondMonitor_StaysThereWhileItIsConnected()
    {
        var stored = new ConsoleWindowPlacement(2200, 100, 1200, 800, false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop, Right]);

        Assert.Equal(new WindowRect(2200, 100, 1200, 800), opening.Bounds);
    }

    /// <summary>The second monitor was unplugged: the rect names coordinates that no longer exist.</summary>
    [Fact]
    public void Open_StoredRectOnAMonitorThatIsGone_FallsBackToTheFirstRunPlacement()
    {
        var stored = new ConsoleWindowPlacement(2200, 100, 1200, 800, true);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowRect(240, 66, 1440, 900), opening.Bounds);
        // Maximized belonged to the monitor that is gone; the fallback is the plain default.
        Assert.False(opening.Maximize);
    }

    [Fact]
    public void Open_StoredRectOnlyJustTouchingAMonitor_CountsAsGone()
    {
        // 20 px of window inside the work area: no title bar to grab.
        var stored = new ConsoleWindowPlacement(1900, 100, 1200, 800, false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowRect(240, 66, 1440, 900), opening.Bounds);
    }

    [Fact]
    public void Open_StoredRectHangingOffTheEdgeOfAMonitor_IsPulledBackInside()
    {
        var stored = new ConsoleWindowPlacement(1000, 500, 1200, 800, false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop]);

        Assert.Equal(new WindowRect(720, 232, 1200, 800), opening.Bounds);
    }

    /// <summary>Moved from a large display to a smaller one (or the scale changed).</summary>
    [Fact]
    public void Open_StoredRectLargerThanItsWorkArea_ShrinksToFit()
    {
        var stored = new ConsoleWindowPlacement(0, 0, 1800, 1000, false);

        var opening = ConsoleWindowFit.Open(stored, [ScaledLaptop]);

        Assert.Equal(new WindowRect(0, 0, 1280, 672), opening.Bounds);
    }

    /// <summary>A monitor left of and above the primary has a negative origin in both axes.</summary>
    [Fact]
    public void Open_StoredRectOnAMonitorLeftOfAndAboveThePrimary_StaysThere()
    {
        var leftAbove = new WindowRect(-2560, -400, 2560, 1400);
        var stored = new ConsoleWindowPlacement(-2700, -300, 1200, 800, false);

        var opening = ConsoleWindowFit.Open(stored, [Desktop, leftAbove]);

        // Pulled in off its left edge, kept on that monitor.
        Assert.Equal(new WindowRect(-2560, -300, 1200, 800), opening.Bounds);
        Assert.False(opening.Maximize);
    }

    /// <summary>A menu bar or a top taskbar: the title bar must come out from under it.</summary>
    [Fact]
    public void Open_StoredRectAboveAWorkAreaStartingBelowABar_IsPulledDown()
    {
        var stored = new ConsoleWindowPlacement(200, 0, 1200, 800, false);

        var opening = ConsoleWindowFit.Open(stored, [new WindowRect(0, 34, 1470, 922)]);

        Assert.Equal(new WindowRect(200, 34, 1200, 800), opening.Bounds);
    }

    /// <summary>A maximized rect saved by an older build, or a monitor whose scale went up since.</summary>
    [Fact]
    public void Open_StoredMaximizedLargerThanItsMonitor_ShrinksAndStillMaximizes()
    {
        var stored = new ConsoleWindowPlacement(0, 0, 2400, 1300, true);

        var opening = ConsoleWindowFit.Open(stored, [ScaledLaptop]);

        Assert.Equal(new WindowRect(0, 0, 1280, 672), opening.Bounds);
        Assert.True(opening.Maximize);
    }

    [Theory]
    [InlineData(300, 120, 1100, 700, true)]
    [InlineData(-1500, 40, 1200, 800, true)]   // on a monitor to the left of the primary
    [InlineData(-32000, -32000, 160, 39, false)] // exactly what Windows reports for a minimized window
    [InlineData(-32000, -32000, 1280, 720, false)]
    [InlineData(80, 80, 160, 39, false)]       // on screen but too small to grab
    public void IsSavable_OnlyARectAHostCouldReach(int left, int top, int width, int height, bool savable)
        => Assert.Equal(savable, ConsoleWindowFit.IsSavable(new WindowRect(left, top, width, height)));
}
