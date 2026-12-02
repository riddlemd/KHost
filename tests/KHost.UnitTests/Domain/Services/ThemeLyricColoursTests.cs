using System.Text.RegularExpressions;
using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.Domain.Services.BurnIn;
using KHost.UnitTests.Domain.Services.Visualisations;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The theme's lyric colours are written once per language: the burn-in, the colour-blind
/// adjustment, the venue dialog's defaults and the screen's own page must all name the same two.</summary>
/// <remarks>Apart, the colour-blind adjustment judges one fallback while another is painted, and the
/// dialog opens a picker on a colour the screen never draws.</remarks>
public class ThemeLyricColoursTests
{
    [Fact]
    public void ThePainter_PaintsTheColoursTheColourBlindAdjustmentJudges()
    {
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeActive), Hex(TimedLyricsPainter.ThemeActive));
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeInactive), Hex(TimedLyricsPainter.ThemeInactive));
    }

    [Fact]
    public void TheVenueDialogsDefaults_AreTheThemeColours()
    {
        Assert.Equal(ScreenColourDefaults.LyricsSung, Hex(ColorBlindSafeLyrics.ThemeActive));
        Assert.Equal(ScreenColourDefaults.LyricsUnsung, Hex(ColorBlindSafeLyrics.ThemeInactive));
    }

    [Fact]
    public void TheScreensOwnColours_AreTheThemeColours()
    {
        var script = File.ReadAllText(Path.Combine(
            VisualiserPresetServiceTests.RepositoryRoot(), "src", "KHost.LocalScreen", "screen-ui", "lyrics-overlay.js"));
        var own = Regex.Match(script, @"OWN_COLOURS = \{ sung: '(#[0-9a-f]{6})', unsung: '(#[0-9a-f]{6})'");

        Assert.True(own.Success, "OWN_COLOURS not found in lyrics-overlay.js");
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeActive), own.Groups[1].Value);
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeInactive), own.Groups[2].Value);
    }

    private static string Hex(LyricColor colour) => $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}";

    private static string Hex(SkiaSharp.SKColor colour) => $"#{colour.Red:x2}{colour.Green:x2}{colour.Blue:x2}";
}
