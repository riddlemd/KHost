using System.Text.Json;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The host kills the process to close a screen, so writes schedule as the window moves.</summary>
public class WindowPlacementStoreTests : IDisposable
{
    // The store's own wait, so a step one tick short of it must write nothing.
    private static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(400);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"khost-placement-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Read_NothingStored_IsNull()
        => Assert.Null(Store("Screen 1").Read());

    [Fact]
    public void Schedule_ThenDispose_WritesWhatWasScheduled()
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(120, 80, 1600, 900, false));

        var placement = Store("Screen 1").Read();

        Assert.Equal(new WindowPlacement(120, 80, 1600, 900, false), placement);
    }

    /// <summary>Full screen is a flag, not the monitor's pixels, so it may come back elsewhere.</summary>
    [Fact]
    public void Schedule_FullScreen_RemembersTheFlagAndTheWindowUnderneath()
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(10, 20, 1280, 720, true));

        var placement = Store("Screen 1").Read();

        Assert.True(placement!.FullScreen);
        Assert.Equal(1280, placement.Width);
    }

    /// <summary>Windows reports a minimized window at -32000,-32000 with a title-bar-sized rect,
    /// and the move handler fires as it minimizes. Storing that restores the window there on every
    /// later launch, where no click can reach it.</summary>
    [Theory]
    [InlineData(-32000, -32000, 160, 39)]   // exactly what Windows reports for a minimized window
    [InlineData(-32000, -32000, 1280, 720)] // minimized origin, ordinary size
    [InlineData(80, 80, 160, 39)]           // on screen, but too small to grab
    public void Schedule_AnUnreachablePlacement_IsNotStored(int left, int top, int width, int height)
    {
        using (var store = Store("Screen 1"))
        {
            store.Schedule(new WindowPlacement(120, 80, 1600, 900, false));
            store.Schedule(new WindowPlacement(left, top, width, height, false));
        }

        // The last good placement survives rather than being overwritten by the bad one.
        Assert.Equal(new WindowPlacement(120, 80, 1600, 900, false), Store("Screen 1").Read());
    }

    /// <summary>Recovers a file written before the guard existed.</summary>
    [Fact]
    public void Read_AnUnreachablePlacementAlreadyOnDisk_IsTreatedAsNothingStored()
    {
        var path = Path.Combine(_root, "cache", "screens", "Screen 1.window.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new WindowPlacement(-32000, -32000, 160, 39, false)));

        // Null opens the window at the default, which is reachable; returning it would restore the
        // window somewhere the host can never click.
        Assert.Null(Store("Screen 1").Read());
    }

    [Fact]
    public void Schedule_ANegativeOriginOnASecondMonitor_IsStillStored()
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(-1920, -200, 1920, 1080, false));

        // A monitor left of or above the primary is an ordinary setup, not a minimized window.
        Assert.Equal(-1920, Store("Screen 1").Read()!.Left);
    }

    /// <summary>Two screens on one machine each keep their own window.</summary>
    [Fact]
    public void Schedule_DifferentScreens_DoNotShareAPlacement()
    {
        using (var one = Store("Screen 1"))
            one.Schedule(new WindowPlacement(0, 0, 800, 600, false));

        using (var two = Store("Screen 2"))
            two.Schedule(new WindowPlacement(900, 100, 1920, 1080, false));

        Assert.Equal(800, Store("Screen 1").Read()!.Width);
        Assert.Equal(1920, Store("Screen 2").Read()!.Width);
    }

    /// <summary>A zero-sized window is invisible and can't be dragged back, so it reads unstored.</summary>
    [Theory]
    [InlineData(0, 720)]
    [InlineData(1280, 0)]
    public void Read_StoredWindowHasNoSize_IsIgnored(int width, int height)
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(10, 10, width, height, false));

        Assert.Null(Store("Screen 1").Read());
    }

    /// <summary>A half-written or hand-edited file must not stop the screen opening.</summary>
    [Fact]
    public void Read_FileIsNotJson_IsNullRatherThanThrowing()
    {
        var path = Path.Combine(_root, "cache", "screens", "Screen 1.window.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");

        Assert.Null(Store("Screen 1").Read());
    }

    /// <summary>Only the last position is written; a drag must not leave a file per pixel.</summary>
    [Fact]
    public void Schedule_ManyTimes_KeepsOnlyTheLast()
    {
        using (var store = Store("Screen 1"))
        {
            store.Schedule(new WindowPlacement(1, 1, 100, 100, false));
            store.Schedule(new WindowPlacement(2, 2, 200, 200, false));
            store.Schedule(new WindowPlacement(3, 3, 300, 300, false));
        }

        Assert.Equal(new WindowPlacement(3, 3, 300, 300, false), Store("Screen 1").Read());
    }

    private static readonly WindowBounds Current = new(1470, 31, 1920, 1049);
    private static readonly WindowBounds BeforeFullScreen = new(200, 150, 1280, 720);
    private static readonly WindowBounds BeforeMaximize = new(1600, 100, 1280, 720);

    [Fact]
    public void Capture_Windowed_RemembersTheWindowAsItIs()
        => Assert.Equal(
            new WindowPlacement(1470, 31, 1920, 1049, false, false),
            WindowPlacement.Capture(Current, false, false, BeforeMaximize, false, BeforeFullScreen));

    /// <summary>Remembering the work area as the window's size is how a restore came back as large
    /// as the monitor with no way to un-maximize.</summary>
    [Fact]
    public void Capture_Maximized_RemembersTheWindowUnderneathAndTheFlag()
        => Assert.Equal(
            new WindowPlacement(1600, 100, 1280, 720, false, true),
            WindowPlacement.Capture(Current, false, true, BeforeMaximize, false, BeforeFullScreen));

    [Fact]
    public void Capture_FullScreen_RemembersTheWindowItLeavesTo()
        => Assert.Equal(
            new WindowPlacement(200, 150, 1280, 720, true, false),
            WindowPlacement.Capture(Current, false, false, BeforeMaximize, true, BeforeFullScreen));

    /// <summary>Full screen entered from maximized leaves back to maximized, whose window is the one to keep.</summary>
    [Fact]
    public void Capture_FullScreenFromMaximized_RemembersTheWindowBeneathBoth()
        => Assert.Equal(
            new WindowPlacement(1600, 100, 1280, 720, true, true),
            WindowPlacement.Capture(Current, false, true, BeforeMaximize, true, Current));

    /// <summary>Windows reports a minimizing window at -32000,-32000; nothing is recorded, so the last good
    /// placement stays.</summary>
    [Fact]
    public void Capture_Minimized_RemembersNothing()
        => Assert.Null(WindowPlacement.Capture(new WindowBounds(-32000, -32000, 160, 39), true, false, BeforeMaximize, false, BeforeFullScreen));

    [Fact]
    public void Schedule_Maximized_ReadsBackMaximized()
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(1600, 100, 1280, 720, false, true));

        Assert.True(Store("Screen 1").Read()!.Maximized);
    }

    /// <summary>A file written before the flag existed opens windowed.</summary>
    [Fact]
    public void Read_FileWithoutTheMaximizedFlag_IsNotMaximized()
    {
        var path = Path.Combine(_root, "cache", "screens", "Screen 1.window.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"Left":80,"Top":80,"Width":1280,"Height":720,"FullScreen":false}""");

        var placement = Store("Screen 1").Read();

        Assert.Equal(new WindowPlacement(80, 80, 1280, 720, false, false), placement);
    }

    // MIGRATION: test of the Maximised key; remove with it (no supported update path before 2.8.0)
    /// <summary>Files keep the flag under its older key, so a window left maximized before the rename
    /// still opens maximized.</summary>
    [Fact]
    public void Read_AFileWithTheOlderMaximisedKey_IsMaximized()
    {
        var path = Path.Combine(_root, "cache", "screens", "Screen 1.window.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"Left":80,"Top":80,"Width":1280,"Height":720,"FullScreen":false,"Maximised":true}""");

        var placement = Store("Screen 1").Read();

        Assert.Equal(new WindowPlacement(80, 80, 1280, 720, false, true), placement);
    }

    // MIGRATION: test of the Maximised key; remove with it (no supported update path before 2.8.0)
    /// <summary>Written under the older key too, so an older KHost reading the file still finds it.</summary>
    [Fact]
    public void Schedule_Maximized_WritesTheOlderMaximisedKey()
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(1600, 100, 1280, 720, false, true));

        var json = File.ReadAllText(Path.Combine(_root, "cache", "screens", "Screen 1.window.json"));

        Assert.True(JsonDocument.Parse(json).RootElement.GetProperty("Maximised").GetBoolean());
    }

    /// <summary>A drag reports every frame; the write waits for the window to settle, then lands
    /// without the store being disposed, since the host closes screens by killing them.</summary>
    [Fact]
    public void Schedule_WritesOnlyOnceTheWindowSettles()
    {
        var path = Path.Combine(_root, "cache", "screens", "Screen 1.window.json");
        var time = new FakeTimeProvider();
        using var store = WindowPlacementStore.ForScreen("Screen 1", _root, NullLogger.Instance, time);

        store.Schedule(new WindowPlacement(120, 80, 1600, 900, false));
        Assert.False(File.Exists(path));

        time.Advance(WriteDelay - TimeSpan.FromTicks(1));
        Assert.False(File.Exists(path));

        // The write runs inside the step, so it has finished when the step returns.
        time.Advance(TimeSpan.FromTicks(1));

        Assert.Equal(new WindowPlacement(120, 80, 1600, 900, false), Store("Screen 1").Read());
    }

    /// <summary>A host names screens, so the name reaches a file path as whatever they typed.</summary>
    [Theory]
    [InlineData("Screen 1", "Screen 1")]
    [InlineData("bar/back", "bar_back")]
    [InlineData("  ", "screen")]
    public void SafeFileName_TurnsAnyScreenNameIntoAFileName(string screenId, string expected)
        => Assert.Equal(expected, WindowPlacementStore.SafeFileName(screenId));

    [Fact]
    public void Flush_OverAnExistingFile_LeavesValidJsonAndNoTemporary()
    {
        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(10, 10, 1000, 700, false));

        using (var store = Store("Screen 1"))
            store.Schedule(new WindowPlacement(120, 80, 1600, 900, false));

        Assert.Equal(new WindowPlacement(120, 80, 1600, 900, false), Store("Screen 1").Read());
        Assert.Equal(["Screen 1.window.json"], Directory.GetFiles(Path.Combine(_root, "cache", "screens")).Select(Path.GetFileName));
    }

    /// <summary>The screen closes its logger straight after disposing the store, so a write still running then must
    /// finish, warning included, before Dispose returns.</summary>
    [Fact]
    public async Task Dispose_WhileTheTimersWriteIsRunning_WaitsForItsWarning()
    {
        // A file where the cache folder belongs makes the write fail and log.
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "cache"), "");
        using var logger = new HeldWarningLogger();
        var store = WindowPlacementStore.ForScreen("Screen 1", _root, logger);

        store.Schedule(new WindowPlacement(120, 80, 1600, 900, false));
        Assert.True(logger.Entered.Wait(TimeSpan.FromSeconds(10)), "the timer never wrote");

        var disposing = Task.Run(store.Dispose);
        await Task.WhenAny(disposing, Task.Delay(TimeSpan.FromMilliseconds(300)));
        Assert.False(disposing.IsCompleted, "Dispose returned while the write was still running");

        logger.Release.Set();
        await disposing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, logger.Warnings);
    }

    private WindowPlacementStore Store(string screenId)
        => WindowPlacementStore.ForScreen(screenId, _root, NullLogger.Instance);
}
