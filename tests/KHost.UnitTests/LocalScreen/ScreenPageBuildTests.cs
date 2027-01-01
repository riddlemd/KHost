using System.Text.RegularExpressions;
using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

/// <summary>What <see cref="ScreenPage.Build"/> puts in each page: the options block, the bridge the
/// driver names, and for the room's screen nothing else.</summary>
public class ScreenPageBuildTests
{
    private static string OptionsBlock(ScreenPageOptions options)
        => $"<script>window.khostScreenOptions = {options.ToJson()};</script>";

    // The options are read by screen-options.js as it loads, so they come before every script.
    [Fact]
    public void Build_WritesTheOptionsAheadOfEveryScript()
    {
        var page = ScreenPage.Build(ScreenPageOptions.HostDisplay);
        var block = page.IndexOf(OptionsBlock(ScreenPageOptions.HostDisplay), StringComparison.Ordinal);
        var firstScript = page.IndexOf("KHostBrowserKeys", StringComparison.Ordinal);
        var reader = page.IndexOf("function readScreenOptions", StringComparison.Ordinal);

        Assert.True(block >= 0, "the host display's options are not in its page");
        Assert.True(block < firstScript && block < reader);
        Assert.DoesNotContain(ScreenPage.OptionsMarker, page, StringComparison.Ordinal);
    }

    // The room's screen is index.html with every script inlined, as it always was, plus its options
    // block (everything on) and the options reader: no bridge of anybody else's, no script left out.
    [Fact]
    public void Build_Screen_IsEveryScriptInlinedPlusItsOptions()
    {
        var html = ScreenPage.ReadResource("screen-ui/index.html");
        var expected = Regex.Replace(html, "<script src=\"(?<name>[^\"]+)\"></script>",
            m => $"<script>{ScreenPage.ReadResource($"screen-ui/{m.Groups["name"].Value}")}</script>");
        expected = expected
            .Replace(ScreenPage.OptionsMarker, OptionsBlock(ScreenPageOptions.Screen), StringComparison.Ordinal)
            .Replace(ScreenPage.PreviewHostMarker, string.Empty, StringComparison.Ordinal)
            .Replace(ScreenPage.HostDisplayMarker, string.Empty, StringComparison.Ordinal);

        Assert.Equal(expected, ScreenPage.Build(ScreenPageOptions.Screen));
    }

    [Fact]
    public void Build_Screen_CarriesNoHostDisplay()
    {
        var page = ScreenPage.Build(ScreenPageOptions.Screen);

        Assert.DoesNotContain("function createHostDisplay", page, StringComparison.Ordinal);
        Assert.DoesNotContain("function createPreviewHost", page, StringComparison.Ordinal);
    }

    // The display's bridge must be up before player.js looks for one, and after what it reads.
    [Fact]
    public void Build_HostDisplay_PutsItsBridgeBeforeThePlayerAndAfterTheOptions()
    {
        var page = ScreenPage.Build(ScreenPageOptions.HostDisplay);

        var host = page.IndexOf("function createHostDisplay", StringComparison.Ordinal);
        var bridge = page.IndexOf("window.khostScreen = hostDisplay.bridge;", StringComparison.Ordinal);
        var player = page.IndexOf("if (window.khostScreen) window.khostScreen.receive(handleCommand);", StringComparison.Ordinal);
        var options = page.IndexOf("const screenOptions = readScreenOptions", StringComparison.Ordinal);

        Assert.True(host >= 0, "the host display's script is missing from its page");
        Assert.True(bridge > host && player > bridge, "player.js would look for a bridge the host display has not put up yet");
        Assert.True(host > options, "the host display reads the page's options");
        Assert.DoesNotContain("function createPreviewHost", page, StringComparison.Ordinal);
    }

    // Built without the visualizer, the page never creates the engine, so it need not carry it.
    [Fact]
    public void Build_HostDisplay_LeavesTheVisualizerEngineOut()
    {
        var engine = ScreenPage.ReadResource("screen-ui/butterchurn.min.js");

        Assert.Contains(engine, ScreenPage.Build(ScreenPageOptions.Screen), StringComparison.Ordinal);
        Assert.DoesNotContain(engine, ScreenPage.Build(ScreenPageOptions.HostDisplay), StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=\"butterchurn.min.js\"></script>", ScreenPage.Build(ScreenPageOptions.HostDisplay), StringComparison.Ordinal);
    }
}
