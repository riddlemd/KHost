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

    private ConsoleWindowStore Store(TimeProvider? time = null)
        => new(_root, NullLogger.Instance, time);
}
