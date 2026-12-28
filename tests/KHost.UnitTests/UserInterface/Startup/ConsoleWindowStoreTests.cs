using System.Text.Json;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Startup;

/// <summary>The console's window is closed by the user and the process ends at once, so writes schedule as it moves.</summary>
public sealed class ConsoleWindowStoreTests : IDisposable
{
    private static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(400);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"khost-console-window-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Read_NothingStored_IsNull()
        => Assert.Null(Store().Read());

    [Fact]
    public void Schedule_ThenDispose_WritesWhatWasScheduled()
    {
        using (var store = Store())
            store.Schedule(new ConsoleWindowPlacement(120, 80, 1600, 900, true));

        Assert.Equal(new ConsoleWindowPlacement(120, 80, 1600, 900, true), Store().Read());
        Assert.True(File.Exists(Path.Combine(_root, "cache", "console.window.json")));
    }

    [Fact]
    public void Schedule_ADragOfManyMoves_WritesOnceTheWindowStopsMoving()
    {
        var time = new FakeTimeProvider();
        using var store = Store(time);

        store.Schedule(new ConsoleWindowPlacement(10, 10, 1000, 700, false));
        time.Advance(WriteDelay - TimeSpan.FromMilliseconds(1));
        Assert.Null(Store().Read());

        store.Schedule(new ConsoleWindowPlacement(40, 40, 1000, 700, false));
        time.Advance(WriteDelay - TimeSpan.FromMilliseconds(1));
        Assert.Null(Store().Read());

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(new ConsoleWindowPlacement(40, 40, 1000, 700, false), Store().Read());
    }

    [Theory]
    [InlineData(-32000, -32000, 160, 39)]
    [InlineData(80, 80, 160, 39)]
    public void Schedule_AnUnreachablePlacement_KeepsTheLastGoodOne(int left, int top, int width, int height)
    {
        using (var store = Store())
        {
            store.Schedule(new ConsoleWindowPlacement(120, 80, 1600, 900, false));
            store.Schedule(new ConsoleWindowPlacement(left, top, width, height, false));
        }

        Assert.Equal(new ConsoleWindowPlacement(120, 80, 1600, 900, false), Store().Read());
    }

    [Fact]
    public void Read_AnUnreachablePlacementAlreadyOnDisk_IsTreatedAsNothingStored()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cache"));
        File.WriteAllText(Path.Combine(_root, "cache", "console.window.json"),
            JsonSerializer.Serialize(new ConsoleWindowPlacement(-32000, -32000, 160, 39, false)));

        Assert.Null(Store().Read());
    }

    [Fact]
    public void Read_AFileThatIsNotJson_IsTreatedAsNothingStored()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cache"));
        File.WriteAllText(Path.Combine(_root, "cache", "console.window.json"), "{ not json");

        Assert.Null(Store().Read());
    }

    /// <summary>Files keep the flag under its older key, so a console left maximized before the rename
    /// still opens maximized.</summary>
    [Fact]
    public void Read_AFileWithTheOlderMaximisedKey_IsMaximized()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cache"));
        File.WriteAllText(Path.Combine(_root, "cache", "console.window.json"),
            """{"Left":120,"Top":80,"Width":1600,"Height":900,"Maximised":true}""");

        Assert.Equal(new ConsoleWindowPlacement(120, 80, 1600, 900, true), Store().Read());
    }

    /// <summary>Written under the older key too, so an older KHost reading the file still finds it.</summary>
    [Fact]
    public void Schedule_Maximized_WritesTheOlderMaximisedKey()
    {
        using (var store = Store())
            store.Schedule(new ConsoleWindowPlacement(120, 80, 1600, 900, true));

        var json = File.ReadAllText(Path.Combine(_root, "cache", "console.window.json"));

        Assert.True(JsonDocument.Parse(json).RootElement.GetProperty("Maximised").GetBoolean());
    }

    [Fact]
    public void Flush_OverAnExistingFile_LeavesValidJsonAndNoTemporary()
    {
        using (var store = Store())
            store.Schedule(new ConsoleWindowPlacement(10, 10, 1000, 700, false));

        using (var store = Store())
            store.Schedule(new ConsoleWindowPlacement(120, 80, 1600, 900, true));

        Assert.Equal(new ConsoleWindowPlacement(120, 80, 1600, 900, true), Store().Read());
        Assert.Equal(["console.window.json"], Directory.GetFiles(Path.Combine(_root, "cache")).Select(Path.GetFileName));
    }

    /// <summary>The shell closes its logger straight after disposing the store, so a write still running then must
    /// finish, warning included, before Dispose returns.</summary>
    [Fact]
    public async Task Dispose_WhileTheTimersWriteIsRunning_WaitsForItsWarning()
    {
        // A file where the cache folder belongs makes the write fail and log.
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "cache"), "");
        using var logger = new HeldWarningLogger();
        var store = new ConsoleWindowStore(_root, logger);

        store.Schedule(new ConsoleWindowPlacement(120, 80, 1600, 900, false));
        Assert.True(logger.Entered.Wait(TimeSpan.FromSeconds(10)), "the timer never wrote");

        var disposing = Task.Run(store.Dispose);
        await Task.WhenAny(disposing, Task.Delay(TimeSpan.FromMilliseconds(300)));
        Assert.False(disposing.IsCompleted, "Dispose returned while the write was still running");

        logger.Release.Set();
        await disposing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, logger.Warnings);
    }

    private ConsoleWindowStore Store(TimeProvider? time = null)
        => new(_root, NullLogger.Instance, time);
}
