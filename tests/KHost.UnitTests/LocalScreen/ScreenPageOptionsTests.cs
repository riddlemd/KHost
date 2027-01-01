using System.Text.RegularExpressions;
using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The screen page's parts as properties: one page, with presets for the room's screen, the
/// venue editor's preview and the host display.</summary>
public class ScreenPageOptionsTests
{
    /// <summary>A preset by name, for a theory.</summary>
    internal static ScreenPageOptions Preset(string name) => name switch
    {
        "Screen" => ScreenPageOptions.Screen,
        "Preview" => ScreenPageOptions.Preview,
        "HostDisplay" => ScreenPageOptions.HostDisplay,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>Everything on, as the room's screen always was: a page that reads this and a page
    /// with no block at all (screen-options.js' defaults) behave the same.</summary>
    private const string EverythingOn =
        "{\"visualizer\":true,\"layout\":true,\"introCard\":true,\"stills\":true,\"sound\":true,\"video\":true,"
        + "\"cdgDrawing\":true,\"windowControls\":true,\"reports\":true,\"followPlayhead\":false,\"restWhenHidden\":false}";

    [Fact]
    public void Screen_IsEveryPartOn()
        => Assert.Equal(EverythingOn, ScreenPageOptions.Screen.ToJson());

    // A new ScreenPageOptions starts as the room's screen: a property added later must default to
    // what the room has always had, or the room changes under a release that never meant to touch it.
    [Fact]
    public void ANewOptions_IsTheScreen()
        => Assert.Equal(ScreenPageOptions.Screen, new ScreenPageOptions());

    // Only the bridge differs, and the bridge is not in the page's block: the preview's block is the
    // screen's, so the preview draws exactly what the room would.
    [Fact]
    public void Preview_DiffersFromTheScreenOnlyInItsDriver()
    {
        Assert.Equal(ScreenPageOptions.Screen with { Driver = ScreenPageDriver.Preview }, ScreenPageOptions.Preview);
        Assert.Equal(ScreenPageOptions.Screen.ToJson(), ScreenPageOptions.Preview.ToJson());
    }

    [Fact]
    public void ToJson_LeavesTheDriverOut()
        => Assert.DoesNotContain("driver", ScreenPageOptions.HostDisplay.ToJson(), StringComparison.OrdinalIgnoreCase);

    // Words or the song's own picture, silent, following the room, and nothing of the room's screen
    // around them: no visualizer, rows, title card, stills, window controls or reports.
    [Fact]
    public void HostDisplay_DrawsOnlyTheSongAndMakesNoSoundOrReport()
    {
        var host = ScreenPageOptions.HostDisplay;

        Assert.Equal(ScreenPageDriver.Feed, host.Driver);
        Assert.False(host.Sound);
        Assert.False(host.Reports);
        Assert.False(host.Visualizer);
        Assert.False(host.Layout);
        Assert.False(host.IntroCard);
        Assert.False(host.Stills);
        Assert.False(host.WindowControls);
        Assert.True(host.Video);
        Assert.True(host.CdgDrawing);
        Assert.True(host.FollowPlayhead);
        Assert.True(host.RestWhenHidden);
    }

    [Fact]
    public void HostDisplay_WritesItsPartsIntoThePage()
        => Assert.Equal(
            "{\"visualizer\":false,\"layout\":false,\"introCard\":false,\"stills\":false,\"sound\":false,\"video\":true,"
            + "\"cdgDrawing\":true,\"windowControls\":false,\"reports\":false,\"followPlayhead\":true,\"restWhenHidden\":true}",
            ScreenPageOptions.HostDisplay.ToJson());

    public static TheoryData<string, ScreenPageOptions> Refused => new()
    {
        { "following without the feed", ScreenPageOptions.Screen with { FollowPlayhead = true, Sound = false } },
        { "resting without the feed", ScreenPageOptions.Screen with { RestWhenHidden = true } },
        { "a follower with sound", ScreenPageOptions.HostDisplay with { Sound = true } },
        { "the feed answering", ScreenPageOptions.HostDisplay with { Reports = true } },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Build_ACombinationThePageCannotHonor_IsRefused(string why, ScreenPageOptions options)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => ScreenPage.Build(options));
        Assert.False(string.IsNullOrWhiteSpace(refused.Message), why);
    }

    // The page's defaults (a page with no block) and the C# defaults are one list: the same keys, the
    // same values, so the room's screen reads the same whichever way it is built.
    [Fact]
    public void TheScriptsDefaults_AreTheScreensOptions()
    {
        var script = ScreenPage.ReadResource("screen-ui/screen-options.js");
        var block = Regex.Match(script, @"const SCREEN_OPTION_DEFAULTS = Object\.freeze\(\{(?<body>[\s\S]*?)\}\);");
        Assert.True(block.Success, "SCREEN_OPTION_DEFAULTS not found in screen-options.js");

        var defaults = Regex.Matches(block.Groups["body"].Value, @"^\s*(?<key>[a-zA-Z]+): (?<value>true|false),", RegexOptions.Multiline)
            .ToDictionary(m => m.Groups["key"].Value, m => m.Groups["value"].Value == "true");

        var screen = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, bool>>(ScreenPageOptions.Screen.ToJson())!;

        Assert.Equal(screen.OrderBy(p => p.Key), defaults.OrderBy(p => p.Key));
    }
}
