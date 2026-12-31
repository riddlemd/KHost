using KHost.UserInterface.Startup;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Shared;

/// <summary>The rules both windows share (src/Shared/WindowPlacement.cs), through the console's copy; each window's own
/// policy is tested beside it (ConsoleWindowFitTests, MonitorSpaceTests).</summary>
public sealed class WindowPlacementTests
{
    private static readonly WindowBounds Work = new(0, 0, 1920, 1032);
    private static readonly WindowBounds Opening = new(300, 120, 1100, 700);
    private static readonly WindowBounds Moved = new(200, 100, 1000, 650);
    private static readonly WindowBounds Maximized = new(0, 0, 1920, 1032);

    private readonly FakeTimeProvider _time = new();

    /// <summary>Both executables compile the same file; the screen's copy answers as the console's does.</summary>
    [Theory]
    [InlineData(1800, 100, true)]
    [InlineData(1801, 100, false)]
    [InlineData(300, 972, true)]
    [InlineData(300, 973, false)]
    public void IsReachableOn_TheSameInBothWindows(int left, int top, bool reachable)
    {
        Assert.Equal(reachable, MonitorSpace.IsReachableOn(new WindowBounds(left, top, 1200, 800), Work));
        Assert.Equal(reachable, KHost.LocalScreen.MonitorSpace.IsReachableOn(
            new KHost.LocalScreen.WindowBounds(left, top, 1200, 800), new KHost.LocalScreen.WindowBounds(0, 0, 1920, 1032)));
    }

    /// <summary>A work area smaller than the reach asks only for what there is.</summary>
    [Fact]
    public void IsReachableOn_AWorkAreaSmallerThanTheReach_TakesAWindowCoveringIt()
        => Assert.True(MonitorSpace.IsReachableOn(new WindowBounds(0, 0, 400, 300), new WindowBounds(0, 0, 100, 50)));

    [Fact]
    public void FitOnto_OnNoMonitor_IsNull()
        => Assert.Null(MonitorSpace.FitOnto(new WindowBounds(5000, 100, 1200, 800), [Monitor(Work)], MonitorSpace.MostOverlapped));

    /// <summary>Only monitors it is reachable on are offered to the window's pick, so a sliver never wins.</summary>
    [Fact]
    public void FitOnto_ASliverOnTheMonitorUnderItsCenter_GoesToTheMonitorItCanBeReachedOn()
    {
        // The top monitor's taskbar takes its bottom 40.
        var top = new ScreenMonitor(new WindowBounds(0, 0, 1920, 1000), new WindowBounds(0, 0, 1920, 960));
        var below = Monitor(new WindowBounds(0, 1000, 1920, 1000));

        // Center at y 990 is on the top monitor, but only 40 px of it is in that work area; 60 px is on the one below.
        var fitted = MonitorSpace.FitOnto(new WindowBounds(0, 920, 1200, 140), [top, below], MonitorSpace.MonitorUnder);

        Assert.Equal(new WindowBounds(0, 1000, 1200, 140), fitted);
    }

    [Fact]
    public void Primary_ListedSecond_IsTheOneAtTheOrigin()
    {
        var right = Monitor(new WindowBounds(1920, 0, 2560, 1400));
        var primary = Monitor(Work);

        Assert.Equal(primary, MonitorSpace.Primary([right, primary]));
    }

    [Fact]
    public void Primary_NothingAtTheOrigin_IsTheFirstListed()
    {
        var first = Monitor(new WindowBounds(10, 10, 800, 600));

        Assert.Equal(first, MonitorSpace.Primary([first, Monitor(new WindowBounds(900, 10, 800, 600))]));
    }

    [Fact]
    public void CenteredOn_ALargerWindow_HangsEvenlyOffBothSides()
        => Assert.Equal(new WindowBounds(-50, -25, 1100, 650), MonitorSpace.CenteredOn(1100, 650, new WindowBounds(0, 0, 1000, 600)));

    [Fact]
    public void Capture_Windowed_IsTheWindowAsItIs()
        => Assert.Equal(WindowPlacement.Of(Moved), WindowPlacement.Capture(Moved, false, false, Opening, false, null));

    [Fact]
    public void Capture_Maximized_IsTheRestoreRectAndTheFlag()
        => Assert.Equal(WindowPlacement.Of(Opening, maximized: true), WindowPlacement.Capture(Maximized, false, true, Opening, false, null));

    [Fact]
    public void Capture_Minimized_IsNothing()
        => Assert.Null(WindowPlacement.Capture(new WindowBounds(-32000, -32000, 160, 39), true, false, Opening, false, Opening));

    /// <summary>A window that doesn't remember full screen (the console) records nothing while it is.</summary>
    [Fact]
    public void Capture_FullScreenWithNoRestoreRect_IsNothing()
        => Assert.Null(WindowPlacement.Capture(Maximized, false, false, Opening, true, null));

    [Fact]
    public void Capture_FullScreenWithARestoreRect_IsThatRectAndTheFlag()
        => Assert.Equal(WindowPlacement.Of(Moved, fullScreen: true), WindowPlacement.Capture(Maximized, false, false, Opening, true, Moved));

    [Fact]
    public void ForMaximized_NothingSeenSinceOpening_IsTheOpeningRect()
        => Assert.Equal(Opening, Memory().ForMaximized());

    [Fact]
    public void ForMaximized_AfterAWindowHeldStill_IsThatWindow()
    {
        var memory = Memory();
        memory.Windowed(Moved);
        _time.Advance(NormalBoundsMemory.SettleTime);

        Assert.Equal(Moved, memory.ForMaximized());
    }

    /// <summary>A rect seen just before the maximize (its own frames, read as a window before the window says it is
    /// maximized) is not the one to go back to.</summary>
    [Fact]
    public void ForMaximized_ARectSeenTooBrieflyBeforeIt_IsNotTaken()
    {
        var memory = Memory();
        memory.Windowed(Moved);
        _time.Advance(TimeSpan.FromSeconds(5));
        memory.Windowed(Maximized);
        _time.Advance(NormalBoundsMemory.SettleTime - TimeSpan.FromMilliseconds(1));

        Assert.Equal(Moved, memory.ForMaximized());
    }

    /// <summary>The same rect reported again (a move event with no move) keeps the time it was first seen.</summary>
    [Fact]
    public void Windowed_TheSameRectAgain_KeepsWhenItWasFirstSeen()
    {
        var memory = Memory();
        memory.Windowed(Moved);
        _time.Advance(NormalBoundsMemory.SettleTime / 2);
        memory.Windowed(Moved);
        _time.Advance(NormalBoundsMemory.SettleTime / 2);

        Assert.Equal(Moved, memory.ForMaximized());
    }

    /// <summary>Once dropped as a maximize's frame, a rect stays dropped however long the window stays maximized.</summary>
    [Fact]
    public void ForMaximized_AskedAgainLater_StillAnswersTheRectFromBefore()
    {
        var memory = Memory();
        memory.Windowed(Maximized);
        memory.ForMaximized();
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(Opening, memory.ForMaximized());
    }

    [Fact]
    public void ForMaximized_ATrustedRestoreRect_IsTakenAndKept()
    {
        var memory = Memory();

        Assert.Equal(Moved, memory.ForMaximized(Moved));
        Assert.Equal(Moved, memory.ForMaximized());
    }

    [Fact]
    public void ForMaximized_AnUnreachableTrustedRect_IsIgnored()
        => Assert.Equal(Opening, Memory().ForMaximized(new WindowBounds(-32000, -32000, 160, 39)));

    [Fact]
    public void Windowed_AMinimizedRect_IsNeverTaken()
    {
        var memory = Memory();
        memory.Windowed(new WindowBounds(-32000, -32000, 160, 39));
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(Opening, memory.ForMaximized());
    }

    private NormalBoundsMemory Memory() => new(Opening, _time);

    private static ScreenMonitor Monitor(WindowBounds area) => new(area, area);
}
