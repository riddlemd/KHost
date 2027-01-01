using System.Text.RegularExpressions;
using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The page restates each component's description (screen-ui/components/, lyric-progress.js)
/// to place it with no round trip; this holds the restatement to the one in ScreenComponents, so a
/// component the host calls a band is never laid out as a badge, or shown at a moment the editor
/// says it has nothing for.</summary>
public class ScreenPageComponentsTests
{
    private static readonly string[] AllMoments = ["between", "singing"];

    /// <summary>The script a component registers in.</summary>
    private static string ScriptOf(ScreenComponentInfo info)
        => ScreenPage.ReadResource(info.Item == ScreenItem.LyricProgress ? "screen-ui/lyric-progress.js" : $"screen-ui/components/{info.Key}.js");

    /// <summary>What the registration says before its create: band, sized, moments.</summary>
    private static (bool Band, bool Sized, string[] Moments) Registration(ScreenComponentInfo info)
    {
        var script = ScriptOf(info);
        var start = script.IndexOf($"registerComponent('{info.Key}', {{", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{info.Key} never registers");

        var head = script[start..script.IndexOf("create(", start, StringComparison.Ordinal)];
        var moments = Regex.Match(head, @"moments:\s*(\[[^\]]*\]|SCREEN_SONG_MOMENTS)");
        var list = !moments.Success ? AllMoments
            : moments.Groups[1].Value == "SCREEN_SONG_MOMENTS" ? ["singing"]
            : Regex.Matches(moments.Groups[1].Value, "'([a-z]+)'").Select(m => m.Groups[1].Value).ToArray();

        return (head.Contains("band: true", StringComparison.Ordinal), !head.Contains("sized: false", StringComparison.Ordinal), list);
    }

    public static TheoryData<ScreenItem> Items() => new(ScreenComponents.All.Select(c => c.Item));

    [Theory]
    [MemberData(nameof(Items))]
    public void EveryComponent_RegistersOnThePageAsTheHostDescribesIt(ScreenItem item)
    {
        var info = ScreenComponents.Info(item);
        var (band, sized, moments) = Registration(info);

        Assert.Equal(info.IsBand, band);
        Assert.Equal(info.HasSize, sized);
        Assert.Equal(
            ScreenComponents.Moments.Where(m => info.Moments.HasFlag(m.Moment)).Select(m => m.Key),
            moments);
    }

    [Fact]
    public void ThePagesMoments_AreTheHostsKeysInTheHostsOrder()
    {
        var script = ScreenPage.ReadResource("screen-ui/screen-components.js");
        var listed = Regex.Match(script, @"const SCREEN_MOMENTS = \[([^\]]*)\];").Groups[1].Value;

        Assert.Equal(ScreenComponents.Moments.Select(m => m.Key), Regex.Matches(listed, "'([a-z]+)'").Select(m => m.Groups[1].Value));
    }

    /// <summary>Each component file loads in the host's order, so ties in a row break the same way
    /// in the editor's list and on the screen.</summary>
    [Fact]
    public void ThePageLoadsTheComponentsInTheHostsOrder()
    {
        var page = ScreenPage.Build(ScreenPageOptions.Screen);

        var order = ScreenComponents.All
            .Select(c => (c.Key, At: page.IndexOf($"registerComponent('{c.Key}'", StringComparison.Ordinal)))
            .ToList();

        Assert.All(order, o => Assert.True(o.At >= 0, $"{o.Key} is not on the page"));
        Assert.Equal(order.Select(o => o.Key), order.OrderBy(o => o.At).Select(o => o.Key));
    }
}
