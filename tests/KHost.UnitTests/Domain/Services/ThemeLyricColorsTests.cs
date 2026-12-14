using System.Text.RegularExpressions;
using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.Domain.Services.BurnIn;
using KHost.UnitTests.Domain.Services.Visualisations;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The theme's lyric colors are written once per language: the burn-in, the color-blind
/// adjustment, the venue dialog's defaults and the screen's own page must all name the same two.</summary>
/// <remarks>Apart, the color-blind adjustment judges one fallback while another is painted, and the
/// dialog opens a picker on a color the screen never draws.</remarks>
public class ThemeLyricColorsTests
{
    [Fact]
    public void ThePainter_PaintsTheColorsTheColorBlindAdjustmentJudges()
    {
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeActive), Hex(TimedLyricsPainter.ThemeActive));
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeInactive), Hex(TimedLyricsPainter.ThemeInactive));
    }

    [Fact]
    public void TheVenueDialogsDefaults_AreTheThemeColors()
    {
        Assert.Equal(ScreenColorDefaults.LyricsSung, Hex(ColorBlindSafeLyrics.ThemeActive));
        Assert.Equal(ScreenColorDefaults.LyricsUnsung, Hex(ColorBlindSafeLyrics.ThemeInactive));
    }

    [Fact]
    public void TheScreensOwnColors_AreTheThemeColors()
    {
        var script = File.ReadAllText(Path.Combine(
            VisualiserPresetServiceTests.RepositoryRoot(), "src", "KHost.LocalScreen", "screen-ui", "lyrics-overlay.js"));
        var own = Regex.Match(script, @"OWN_COLORS = \{ sung: '(#[0-9a-f]{6})', unsung: '(#[0-9a-f]{6})'");

        Assert.True(own.Success, "OWN_COLORS not found in lyrics-overlay.js");
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeActive), own.Groups[1].Value);
        Assert.Equal(Hex(ColorBlindSafeLyrics.ThemeInactive), own.Groups[2].Value);
    }

    private static string Hex(LyricColor color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    private static string Hex(SkiaSharp.SKColor color) => $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}";
}
