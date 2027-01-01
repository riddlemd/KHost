using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Riftway;

namespace KHost.UnitTests.UserInterface.Startup;

public sealed class NativeShellTests
{
    private static readonly WindowBounds Opening = new(300, 120, 1100, 700);
    private static readonly WindowBounds Zoomed = new(0, 34, 1470, 922);

    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void Given_APageThatTitlesItself_When_TheConsoleWindowHearsTheNewTitle_Then_TheWindowKeepsItsOwn()
    {
        // Given
        var update = new PageTitleUpdatedEventArgs("KHost: Hosting Dashboard");

        // When
        NativeShell.KeepAppTitle(null, update);

        // Then
        Assert.True(update.Cancel);
    }

    /// <summary>A console closed maximized is created hidden and shown once maximized, so it never
    /// appears at its windowed size first (issue 31); every other opening is shown as it is created.</summary>
    [Fact]
    public void WindowOptions_OpeningMaximized_CreatesTheWindowHidden()
    {
        var options = NativeShell.WindowOptions(new ConsoleWindowOpening(new WindowBounds(10, 20, 1280, 800), Maximize: true), null, lockDown: true);

        Assert.False(options.Show);
        Assert.Equal((10, 20, 1280, 800), (options.X, options.Y, options.Width, options.Height));
    }

    [Fact]
    public void WindowOptions_OpeningWindowed_ShowsTheWindowAtItsRememberedPlace()
    {
        var options = NativeShell.WindowOptions(new ConsoleWindowOpening(new WindowBounds(10, 20, 1280, 800), Maximize: false), null, lockDown: true);

        Assert.True(options.Show);
        Assert.Equal((10, 20, 1280, 800), (options.X, options.Y, options.Width, options.Height));
        Assert.False(options.Center);
    }

    [Fact]
    public void WindowOptions_NoKnownMonitor_ShowsTheWindowCenteredAtTheDefaultSize()
    {
        var options = NativeShell.WindowOptions(null, null, lockDown: false);

        Assert.True(options.Show);
        Assert.True(options.Center);
        Assert.Equal((ConsoleWindowFit.DefaultWidth, ConsoleWindowFit.DefaultHeight), (options.Width, options.Height));
        Assert.True(options.WebPreferences?.DevTools);
    }

    [Fact]
    public void CapturePlacement_Windowed_RemembersTheWindowAsItIs()
    {
        var placement = NativeShell.CapturePlacement(new WindowBounds(40, 50, 1200, 800), false, false, false, null, Normal());

        Assert.Equal(new WindowPlacement(40, 50, 1200, 800), placement);
    }

    /// <summary>A minimizing window reports -32000,-32000; nothing is recorded, so the last good placement stays.</summary>
    [Fact]
    public void CapturePlacement_Minimized_RemembersNothing()
        => Assert.Null(NativeShell.CapturePlacement(new WindowBounds(-32000, -32000, 160, 39), true, false, false, null, Normal()));

    /// <summary>The console doesn't remember full screen; the window it was left as stays.</summary>
    [Fact]
    public void CapturePlacement_FullScreen_RemembersNothing()
        => Assert.Null(NativeShell.CapturePlacement(new WindowBounds(0, 0, 1920, 1080), false, false, true, null, Normal()));

    /// <summary>The macOS report: a relaunch that opened maximized came back nearly full screen once un-maximized,
    /// because the maximized frame was kept as the window's own size. Created at the stored rect and maximized at once,
    /// it remembers the rect it was created at.</summary>
    [Fact]
    public void CapturePlacement_MaximizedAsItOpens_RemembersTheRectItWasCreatedAt()
    {
        var placement = NativeShell.CapturePlacement(Zoomed, false, true, false, null, Normal());

        Assert.Equal(WindowPlacement.Of(Opening, maximized: true), placement);
    }

    /// <summary>The maximized frame can arrive a moment before the window says it is maximized, so it is first seen as
    /// a window; it still never becomes the rect un-maximizing returns to.</summary>
    [Fact]
    public void CapturePlacement_MaximizedFrameSeenAsAWindowFirst_KeepsTheRectFromBefore()
    {
        var normal = Normal();
        var moved = new WindowBounds(200, 100, 1000, 650);
        NativeShell.CapturePlacement(moved, false, false, false, null, normal);
        _time.Advance(TimeSpan.FromSeconds(5));

        NativeShell.CapturePlacement(Zoomed, false, false, false, null, normal);
        _time.Advance(TimeSpan.FromMilliseconds(250));
        var placement = NativeShell.CapturePlacement(Zoomed, false, true, false, null, normal);

        Assert.Equal(WindowPlacement.Of(moved, maximized: true), placement);
    }

    /// <summary>Windows keeps the restored rect itself (a maximized window moved to another monitor included).</summary>
    [Fact]
    public void CapturePlacement_MaximizedWithTheRestoredRectFromWindows_RemembersThatRect()
    {
        var restored = new WindowBounds(2100, 80, 1000, 650);

        var placement = NativeShell.CapturePlacement(new WindowBounds(1920, 0, 2560, 1400), false, true, false, restored, Normal());

        Assert.Equal(WindowPlacement.Of(restored, maximized: true), placement);
    }

    /// <summary>Un-maximized, the window is remembered where it went back to.</summary>
    [Fact]
    public void CapturePlacement_UnmaximizedAgain_RemembersTheWindowAndDropsTheFlag()
    {
        var normal = Normal();
        NativeShell.CapturePlacement(Zoomed, false, true, false, null, normal);

        var placement = NativeShell.CapturePlacement(Opening, false, false, false, null, normal);

        Assert.Equal(WindowPlacement.Of(Opening), placement);
    }

    [Theory]
    [InlineData("https://lrclib.net/song/1")]
    [InlineData("http://example.com/")]
    public void OpenInBrowser_AWebLink_OpensInTheBrowserAndNoWindow(string url)
    {
        var links = Substitute.For<IExternalLinkService>();

        var response = NativeShell.OpenInBrowser(Details(url), links, NullLogger.Instance);

        links.Received(1).Open(url);
        Assert.False(response.IsAllowed);
    }

    /// <summary>The OS shell runs what it is handed: a page link naming a file or another scheme
    /// must never reach it.</summary>
    [Theory]
    [InlineData("file:///Applications/Calculator.app")]
    [InlineData("ms-settings:privacy")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    public void OpenInBrowser_AnythingButAWebLink_IsRefused(string url)
    {
        var links = Substitute.For<IExternalLinkService>();

        var response = NativeShell.OpenInBrowser(Details(url), links, NullLogger.Instance);

        links.DidNotReceiveWithAnyArgs().Open(default!);
        Assert.False(response.IsAllowed);
    }

    private NormalBoundsMemory Normal() => new(Opening, _time);

    private static WindowOpenDetails Details(string url) => new(url, "", "", WindowOpenDisposition.ForegroundTab);
}
