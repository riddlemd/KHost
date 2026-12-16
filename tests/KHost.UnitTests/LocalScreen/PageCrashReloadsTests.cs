using KHost.LocalScreen;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.LocalScreen;

/// <summary>A page whose renderer dies is loaded again, but a page that dies every time it loads
/// (out of memory as it starts) must not be reloaded in a tight loop all night.</summary>
public class PageCrashReloadsTests
{
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void AFewCrashes_AreEachLoadedAgain()
    {
        var reloads = new PageCrashReloads(_time);

        Assert.True(reloads.TryTake());
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(reloads.TryTake());
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(reloads.TryTake());
    }

    [Fact]
    public void AFourthCrashWithinAMinute_IsLeftClosed()
    {
        var reloads = new PageCrashReloads(_time);
        for (var i = 0; i < PageCrashReloads.MaxPerMinute; i++) Assert.True(reloads.TryTake());

        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.False(reloads.TryTake());
    }

    [Fact]
    public void ACrashAMinuteAfterTheEarlierOnes_IsLoadedAgain()
    {
        var reloads = new PageCrashReloads(_time);
        for (var i = 0; i < PageCrashReloads.MaxPerMinute; i++) Assert.True(reloads.TryTake());

        _time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));

        Assert.True(reloads.TryTake());
    }
}
