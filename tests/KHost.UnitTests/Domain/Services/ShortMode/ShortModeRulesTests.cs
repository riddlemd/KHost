using System.Globalization;
using System.Text.RegularExpressions;
using KHost.Domain.Services.ShortMode;
using KHost.UnitTests.Domain.Services.Visualisations;

namespace KHost.UnitTests.Domain.Services.ShortMode;

/// <summary>The rules on made-up bars: a bar every 2 s for 200 s, singing until 40 s, a stretch with
/// nobody singing from 40 s to 100 s, and singing again to the end.</summary>
public class ShortModeRulesTests
{
    private const int BarCount = 101;   // bar lines at 0, 2, ... 200
    private static readonly double[] Bars = [.. Enumerable.Range(0, BarCount).Select(i => i * 2.0)];

    // First word at 1 s: no intro to trim.
    private static readonly (double, double)[] Sung = [(1, 39), (100, 199)];

    private static BarFeatures Bar(int chord = 0, double rms = 0.2, int hit = 0)
    {
        var chroma = new double[12]; chroma[chord] = 1;
        var rhythm = new double[BarAnalysis.RhythmSteps]; rhythm[hit] = 1;
        return new BarFeatures(chroma, rms, rhythm);
    }

    /// <summary>Every bar alike unless <paramref name="vary"/> says otherwise.</summary>
    private static BarFeatures[] Features(Func<int, BarFeatures>? vary = null)
        => [.. Enumerable.Range(0, BarCount - 1).Select(i => vary?.Invoke(i) ?? Bar())];

    [Fact]
    public void Plan_AStretchOfLikeMusic_JumpsAsFarAsTheKeptBarsAllow()
    {
        var (_, cuts, left) = ShortModeRules.Plan(Bars, Sung, Features());

        // Stretch 40–100: first bar line at 40 (bar 20), keep two → cut at bar 22 (44 s);
        // next word at 100 (bar 50), keep four before it → land at bar 46 (92 s).
        var cut = Assert.Single(cuts);
        Assert.Equal((44.0, 92.0), (cut.From, cut.To));
        Assert.Equal(1, cut.Match, 6);
        Assert.True(cut.On);
        Assert.Empty(left);
    }

    [Fact]
    public void Plan_AStretchUnderTwentySeconds_IsLeftAlone()
    {
        var (_, cuts, left) = ShortModeRules.Plan(Bars, [(1, 39), (58, 199)], Features());

        Assert.Empty(cuts);
        Assert.Empty(left);
    }

    /// <summary>Every bar its own chord and rhythm: nothing matches anything, so nothing is cut.</summary>
    [Fact]
    public void Plan_NoMatchingBars_LeavesTheStretchInFull()
    {
        var (_, cuts, left) = ShortModeRules.Plan(Bars, Sung, Features(i => Bar(chord: i % 12, hit: i % 16, rms: 0.05 + i * 0.01)));

        Assert.Empty(cuts);
        Assert.Equal([new ShortStretch(39, 100)], left);
    }

    /// <summary>The longest jump would land on a bar 6 dB louder than the one before the cut, so the
    /// rules take the next-longest that steps less than 2 dB.</summary>
    [Fact]
    public void Plan_ALevelStepOverTwoDecibels_IsNotTaken()
    {
        // Bars 44 and 45 (88–92 s) twice as loud: landing on bar 46 is fine (bar 46 is normal), but
        // the comparison is bar-before-cut vs bar-after-landing, so make bar 46 loud instead.
        var features = Features(i => i == 46 ? Bar(rms: 0.4) : Bar());

        var cut = Assert.Single(ShortModeRules.Plan(Bars, Sung, features).Cuts);

        Assert.NotEqual(92.0, cut.To);
        Assert.True(Math.Abs(cut.LoudnessDb) <= ShortModeRules.MaxLevelStepDb);
    }

    [Fact]
    public void Plan_ALongIntro_StartsFourBarsBeforeTheFirstWord()
    {
        var (intro, _, _) = ShortModeRules.Plan(Bars, [(40, 60), (62, 199)], Features());

        Assert.Equal(new ShortIntro(32), intro);
    }

    /// <summary>Four bars before the first word is less than four bars in: nothing worth trimming.</summary>
    [Fact]
    public void Plan_AShortIntro_IsLeftAsWritten()
        => Assert.Null(ShortModeRules.Plan(Bars, [(14, 39), (41, 199)], Features()).Intro);

    /// <summary>The intro is the intro rule's: a long wait before the first word is not a jump.</summary>
    [Fact]
    public void Plan_ALongIntro_IsNotAlsoAJump()
        => Assert.Empty(ShortModeRules.Plan(Bars, [(60, 199)], Features()).Cuts);

    [Fact]
    public void Plan_NoBars_PlansNothing()
    {
        var (intro, cuts, left) = ShortModeRules.Plan([], Sung, []);

        Assert.Null(intro);
        Assert.Empty(cuts);
        Assert.Empty(left);
    }

    /// <summary>The page makes the fades; the rules were approved by ear with these numbers, so the
    /// two copies must not drift apart.</summary>
    [Theory]
    [InlineData("SHORT_CROSSFADE_SECONDS", ShortModeRules.CrossfadeSeconds)]
    [InlineData("SHORT_INTRO_FADE_SECONDS", ShortModeRules.IntroFadeSeconds)]
    public void TheFades_AreTheScreenMixersOwn(string name, double seconds)
    {
        var script = File.ReadAllText(Path.Combine(
            VisualiserPresetServiceTests.RepositoryRoot(), "src", "KHost.LocalScreen", "screen-ui", "stem-mixer.js"));
        var value = Regex.Match(script, $@"const {name} = ([\d.]+);").Groups[1].Value;

        Assert.Equal(seconds, double.Parse(value, CultureInfo.InvariantCulture));
    }
}
