using System.Collections;
using System.Reflection;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;
using KHost.IPC.SignalR;

namespace KHost.UnitTests.IPC.SignalR;

/// <summary>A screen off the loopback address is sent a rewritten load, and everything else about
/// that load has to survive the rewrite.</summary>
public class LoadMediaCommandRewriteTests
{
    private static LoadMediaCommand Populated() => new()
    {
        StreamUrl = "http://127.0.0.1:5251/media/s1/stream.m3u8",
        StreamStartOffset = TimeSpan.FromSeconds(42),
        Tempo = -30,
        Stems = [new StemSource(0, AudioTrackRole.Music, "http://127.0.0.1:5251/media/s1/stem0.ogg", 100)],
        // Every property away from its default, or a rewrite that drops it would still compare
        // equal: WithStreamUrl_CarriesEveryPropertyTheCommandHas checks this sample first.
        IsGraphicsOnly = true,
        ShortPieces = [new ShortPiece(10, 40), new ShortPiece(70, 95)],
        Reload = true,
        SongVolume = 60,
        Graphics = new ScreenGraphics(ScreenGraphics.CdgKind, "http://127.0.0.1:5251/media/s1/karaoke.cdg"),
    };

    private static PropertyInfo[] Properties() =>
        typeof(LoadMediaCommand).GetProperties(BindingFlags.Public | BindingFlags.Instance);

    /// <summary>Equal values, and lists with equal items (a rewrite may copy a list).</summary>
    private static bool Same(object? a, object? b) =>
        a is IEnumerable left and not string && b is IEnumerable right and not string
            ? left.Cast<object?>().SequenceEqual(right.Cast<object?>())
            : Equals(a, b);

    [Fact]
    public void WithStreamUrl_ChangesTheUrlAndNothingElse()
    {
        var original = Populated();

        var rewritten = ScreenServerService.WithStreamUrl(original, "http://192.168.1.10:5251/media/s1/stream.m3u8");

        Assert.Equal("http://192.168.1.10:5251/media/s1/stream.m3u8", rewritten.StreamUrl);
        Assert.Equal(original.StreamStartOffset, rewritten.StreamStartOffset);
        Assert.Equal(original.Tempo, rewritten.Tempo);
        Assert.Equal(original.Stems, rewritten.Stems);
    }

    /// <summary>A screen off the loopback address fetches the disc it draws from the address it reached
    /// the host on, as it fetches the stream.</summary>
    [Fact]
    public void ReachableFrom_ARemoteScreen_FetchesTheStreamAndTheGraphicsFromTheAddressItReached()
    {
        var reachable = ScreenServerService.ReachableFrom(Populated(), "192.168.1.10");

        Assert.Equal("http://192.168.1.10:5251/media/s1/stream.m3u8", reachable.StreamUrl);
        Assert.Equal(new ScreenGraphics("cdg", "http://192.168.1.10:5251/media/s1/karaoke.cdg"), reachable.Graphics);
        Assert.Equal(60, reachable.SongVolume);
    }

    [Fact]
    public void ReachableFrom_AScreenOnThisMachine_IsTheSameLoad()
    {
        var load = Populated();

        Assert.Same(load, ScreenServerService.ReachableFrom(load, "127.0.0.1"));
    }

    [Fact]
    public void ReachableFrom_ALoadWithNoGraphics_StaysWithout()
    {
        var load = new LoadMediaCommand { StreamUrl = "http://127.0.0.1:5251/media/s1/stream.m3u8" };

        var reachable = ScreenServerService.ReachableFrom(load, "192.168.1.10");

        Assert.Null(reachable.Graphics);
        Assert.Equal("http://192.168.1.10:5251/media/s1/stream.m3u8", reachable.StreamUrl);
    }

    /// <summary>The failure this exists for: the rewrite rebuilds the command by hand, so a property
    /// added to it and not added here goes missing only for screens on another address — which is
    /// how Tempo was lost, and the symptom was words drifting on one screen and not another.</summary>
    [Fact]
    public void WithStreamUrl_CarriesEveryPropertyTheCommandHas()
    {
        var original = Populated();

        // A property the sample leaves at its default would pass even when the rewrite drops it,
        // so the next property added to the command fails here until the sample gives it a value.
        var defaults = new LoadMediaCommand();
        var unset = Properties()
            .Where(property => Same(property.GetValue(original), property.GetValue(defaults)))
            .Select(property => property.Name)
            .ToList();
        Assert.True(
            unset.Count == 0,
            $"Populated() leaves these at their defaults: {string.Join(", ", unset)}. Give each a value that isn't.");

        var rewritten = ScreenServerService.WithStreamUrl(original, "http://192.168.1.10:5251/x.m3u8");

        var dropped = Properties()
            .Where(property => property.Name != nameof(LoadMediaCommand.StreamUrl))
            .Where(property => !Same(property.GetValue(original), property.GetValue(rewritten)))
            .Select(property => property.Name)
            .ToList();

        Assert.True(
            dropped.Count == 0,
            $"Not carried through the rewrite: {string.Join(", ", dropped)}. Add them to WithStreamUrl.");
    }
}
