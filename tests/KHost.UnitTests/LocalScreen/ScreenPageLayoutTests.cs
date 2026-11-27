using System.Reflection;
using System.Text.RegularExpressions;
using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The embedded markup never runs here, so a reversed stacking order fails silently.</summary>
public class ScreenPageLayoutTests
{
    private static readonly string Page = ReadEmbeddedPage();

    private static string ReadEmbeddedPage()
    {
        var assembly = typeof(StreamMediaPlayer).Assembly;

        using var stream = assembly.GetManifestResourceStream("screen-ui/index.html")
            ?? throw new InvalidOperationException(
                "The screen page is not embedded under the name this test reads it by. Names come "
                + $"from LogicalName in the csproj; found: {string.Join(", ", assembly.GetManifestResourceNames())}");

        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }

    /// <summary>The venue dialog shows these as what an unset marquee singer or song is drawn in.</summary>
    [Theory]
    [InlineData(".marquee-singer", "--marquee-singer-fg", KHost.UserInterface.Models.ScreenColourDefaults.MarqueeSinger)]
    [InlineData(".marquee-song", "--marquee-song-fg", KHost.UserInterface.Models.ScreenColourDefaults.MarqueeSong)]
    public void AMarqueeNameLeftUnset_IsTheColourTheDialogShows(string selector, string variable, string colour)
        => Assert.Matches(new Regex(Regex.Escape(selector) + @"\s*\{\s*color:\s*var\(" + Regex.Escape(variable) + @",\s*" + Regex.Escape(colour) + @"\)"), Page);

    /// <summary>The number that decides which of two overlapping things the room actually sees.</summary>
    private static int ZIndexOf(string selector)
    {
        var match = Regex.Match(Page, Regex.Escape(selector) + @"\s*\{[^}]*?z-index:\s*(\d+)", RegexOptions.Singleline);

        Assert.True(match.Success, $"No z-index found on '{selector}'.");

        return int.Parse(match.Groups[1].Value);
    }

    /// <summary>A band covering a code stops it scanning with no sign why, so a badge must win.</summary>
    [Fact]
    public void ABadgeSitsAboveTheMarquee()
        => Assert.True(ZIndexOf(".kh-row > [data-kind=\"badge\"]") > ZIndexOf(".kh-marquee"),
            "A QR code covered by the marquee cannot be scanned, and nothing on screen says so.");

    /// <summary>The layout gives every badge its stacking order; a component's own z-index would
    /// slice between them.</summary>
    [Fact]
    public void TheRowIsWhatCarriesTheStackingOrder()
    {
        foreach (var component in new[] { ".kh-qr", ".kh-break-music", ".kh-chip", ".kh-logo", ".kh-progress" })
            Assert.DoesNotMatch(new Regex(Regex.Escape(component) + @"\s*\{[^}]*?z-index", RegexOptions.Singleline), Page);
        Assert.DoesNotMatch(new Regex(@"\.kh-row\s*\{[^}]*?z-index", RegexOptions.Singleline), Page);
        Assert.DoesNotMatch(new Regex(@"\.kh-bandstack\s*\{[^}]*?z-index", RegexOptions.Singleline), Page);
    }

    /// <summary>The words sit between the layout's rows; a layout with a z-index of its own, or one
    /// after the still in the page, would lift the words over a still, the next-singer card and
    /// "Lost the host".</summary>
    [Fact]
    public void AStillAndTheCardsStillCoverTheWords()
    {
        Assert.DoesNotMatch(new Regex(@"#screen-layout\s*\{[^}]*?z-index", RegexOptions.Singleline), Page);
        Assert.DoesNotMatch(new Regex(@"#words\s*\{[^}]*?z-index", RegexOptions.Singleline), Page);

        var layout = Page.IndexOf("<div id=\"screen-layout\">", StringComparison.Ordinal);
        Assert.True(layout >= 0, "the layout is missing from the page");
        foreach (var cover in new[] { "<img id=\"still\"", "<div id=\"nextSinger\"", "<div id=\"hostlost\"" })
            Assert.True(Page.IndexOf(cover, StringComparison.Ordinal) > layout, $"{cover} comes before the words, so they would draw over it");
    }

    /// <summary>The words are everything between the two rows, at full width, so no component can
    /// sit over a line: a column of top row, words, bottom row, the words taking what is left.</summary>
    [Fact]
    public void TheWordsFillEverythingBetweenTheRows()
    {
        Assert.Matches(new Regex(@"#screen-layout\s*\{[^}]*display:\s*flex;[^}]*flex-direction:\s*column;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"#words\s*\{[^}]*flex:\s*1 1 0;[^}]*min-height:\s*0;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-row\s*\{[^}]*flex:\s*none;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(
            @"<div id=""screen-layout"">\s*<div class=""kh-row"" id=""screen-row-top"" data-row=""top""></div>\s*"
            + @"<div id=""words"">\s*<canvas id=""lyrics""[^>]*>\s*</canvas>.*?<div id=""intro-layer""></div>.*?<div id=""lyric-outro""></div>\s*</div>\s*"
            + @"<div class=""kh-row"" id=""screen-row-bottom"" data-row=""bottom""></div>\s*</div>", RegexOptions.Singleline), Page);
    }

    /// <summary>Bands in a row share one stretching column; a row with no band has a gap that takes
    /// the spare width, and goes when a band takes it instead.</summary>
    [Fact]
    public void BandsStretchAndTheGapGoesBesideThem()
    {
        Assert.Matches(new Regex(@"\.kh-bandstack\s*\{[^}]*flex:\s*1 1 0;[^}]*flex-direction:\s*column;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-gap\s*\{\s*flex:\s*1 1 0;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-gap\[data-idle=""true""\]\s*\{\s*display:\s*none;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-row > \[data-kind=""badge""\]\s*\{[^}]*flex:\s*none;", RegexOptions.Singleline), Page);
    }

    /// <summary>A component reserved for the song keeps its room out of sight; an off one takes none.</summary>
    [Fact]
    public void AReservedComponentKeepsItsRoomOutOfSight()
    {
        Assert.Matches(new Regex(@"#screen-layout \[data-layout-state=""reserved""\]\s*\{\s*visibility:\s*hidden;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-parked\s*\{\s*display:\s*none;", RegexOptions.Singleline), Page);
    }

    /// <summary>The size steps the layout sends, as the scale every badge's size is a multiple of.</summary>
    [Theory]
    [InlineData("small", "0.78")]
    [InlineData("medium", "1")]
    [InlineData("large", "1.35")]
    [InlineData("extra-large", "1.7")]
    public void EachSizeStepIsItsScale(string size, string scale)
        => Assert.Matches(new Regex(@"\[data-component\]\[data-size=""" + size + @"""\]\s*\{\s*--kh-item-scale:\s*" + Regex.Escape(scale) + ";"), Page);

    /// <summary>Full screen is how a room runs; a window's bar left over the picture is in every song.</summary>
    [Fact]
    public void TheTitleBarAndEdgesHideInFullScreen()
    {
        Assert.Matches(new Regex(@":root\[data-fullscreen=""true""\] \.kh-titlebar\s*,[^{]*:root\[data-fullscreen=""true""\] \.kh-resize-edge[^{]*\{\s*display:\s*none;", RegexOptions.Singleline), Page);
    }

    /// <summary>The window's controls float over the picture; a stage that gave them a row of its own
    /// would letterbox every song into a shorter window than the one the room sees.</summary>
    [Fact]
    public void TheStageFillsTheWholeWindow()
    {
        Assert.Matches(new Regex(@"#stage\s*\{[^}]*position:\s*absolute;[^}]*inset:\s*0;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-titlebar\s*\{[^}]*position:\s*fixed;", RegexOptions.Singleline), Page);
        Assert.DoesNotMatch(new Regex(@"body\s*\{[^}]*display:\s*flex", RegexOptions.Singleline), Page);
    }

    /// <summary>The strip is grabbed, not seen: a background or a title would sit over every song.</summary>
    [Fact]
    public void TheDragStripIsInvisible()
    {
        Assert.DoesNotMatch(new Regex(@"\.kh-titlebar\s*\{[^}]*background", RegexOptions.Singleline), Page);
        Assert.DoesNotContain("kh-titlebar__title", Page, StringComparison.Ordinal);
    }

    /// <summary>White alone vanishes over a bright picture and black over a dark one; both are needed.</summary>
    [Fact]
    public void TheButtonGlyphsAreWhiteWithABlackOutline()
    {
        Assert.Matches(new Regex(@"\.kh-titlebar__button\s*\{[^}]*color:\s*#fff;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@"\.kh-titlebar__button svg\s*\{[^}]*stroke:\s*currentColor;[^}]*filter:\s*drop-shadow\([^)]*#000\)", RegexOptions.Singleline), Page);
    }

    /// <summary>A resting pointer fades the buttons; one on them must still be able to press them.</summary>
    [Fact]
    public void IdleButtonsFadeButNotWhileHovered()
    {
        Assert.Matches(new Regex(@":root\[data-pointer-idle=""true""\] \.kh-titlebar__buttons\s*\{\s*opacity:\s*0;", RegexOptions.Singleline), Page);
        Assert.Matches(new Regex(@":root\[data-pointer-idle=""true""\] \.kh-titlebar__buttons:hover\s*\{\s*opacity:\s*1;", RegexOptions.Singleline), Page);
    }

    /// <summary>A maximised window is the picture alone; double-clicking the strip is the way out, so
    /// the strip itself must stay.</summary>
    [Fact]
    public void MaximisedHidesTheButtonsButKeepsTheStrip()
    {
        Assert.Matches(new Regex(@":root\[data-maximised=""true""\] \.kh-titlebar__buttons\s*,[^{]*\{\s*display:\s*none;", RegexOptions.Singleline), Page);
        Assert.DoesNotMatch(new Regex(@":root\[data-maximised=""true""\] \.kh-titlebar\s*[,{]", RegexOptions.Singleline), Page);
    }

    /// <summary>The strip sits over the picture's top edge, so it has to be the one that wins there.</summary>
    [Fact]
    public void TheDragStripSitsAboveEverythingOnTheStage()
        => Assert.True(ZIndexOf(".kh-titlebar") > ZIndexOf(".kh-row > [data-kind=\"badge\"]"),
            "Under a badge, the strip would stop moving the window wherever a code sat.");
}
