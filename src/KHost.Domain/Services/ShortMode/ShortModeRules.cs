using KHost.Abstractions.Models;

namespace KHost.Domain.Services.ShortMode;

/// <summary>The rules that turn a song's bars, words and backing track into a <see cref="ShortPlan"/>.</summary>
/// <remarks>Approved by ear on War Pigs, Tom Sawyer and the O'Jays' Stairway to Heaven, and ported
/// from <c>mockups/short-mode/ref_v1.py</c>, which the C# must agree with bar for bar. Changing any
/// number here changes which cuts a song gets: bump <see cref="Version"/> so every plan is worked
/// out again.</remarks>
public static class ShortModeRules
{
    /// <summary>Plans made under other rules are worked out again.</summary>
    public const int Version = 1;

    /// <summary>A stretch with nobody singing this long is worth a look.</summary>
    public const double MinStretchSeconds = 20;

    /// <summary>Bars kept after the last word, so it rings out.</summary>
    public const int KeepAfterBars = 2;

    /// <summary>Bars kept before the next word, so the singer can find it.</summary>
    public const int LeadInBars = 4;

    /// <summary>Bars compared either side of a seam.</summary>
    public const int ContextBars = 4;

    /// <summary>A jump (or intro trim) must skip at least this many bars to be worth a seam.</summary>
    public const int MinSaveBars = 4;

    /// <summary>How alike the music either side of a seam must be, 0 to 1.</summary>
    public const double MinMatch = 0.77;

    /// <summary>How far the level may step at a seam, either way.</summary>
    public const double MaxLevelStepDb = 2.0;

    /// <summary>A trimmed intro starts this many bars before the first word.</summary>
    public const int IntroBars = 4;

    /// <summary>The equal-power crossfade at each seam, made by the screen's mixer
    /// (<c>SHORT_CROSSFADE_SECONDS</c>, held equal by a test).</summary>
    public const double CrossfadeSeconds = 0.12;

    /// <summary>The fade-in of a trimmed intro, made by the screen's mixer
    /// (<c>SHORT_INTRO_FADE_SECONDS</c>, held equal by a test).</summary>
    public const double IntroFadeSeconds = 0.5;

    /// <summary>The intro trim, the jumps, and the stretches no jump fitted.</summary>
    /// <param name="bars">Bar lines in song seconds, in order.</param>
    /// <param name="sung">Each syllable's start and end, in song seconds.</param>
    /// <param name="features">One per bar, as <see cref="BarAnalysis.Of"/> gives them.</param>
    public static (ShortIntro? Intro, IReadOnlyList<ShortCut> Cuts, IReadOnlyList<ShortStretch> LeftInFull) Plan(
        IReadOnlyList<double> bars, IReadOnlyList<(double Start, double End)> sung, IReadOnlyList<BarFeatures> features)
    {
        if (bars.Count < 2 || sung.Count == 0 || features.Count == 0) return (null, [], []);

        var cuts = new List<ShortCut>();
        var left = new List<ShortStretch>();

        foreach (var (from, to) in Stretches(sung))
        {
            if (Jump(bars, features, from, to) is { } cut) cuts.Add(cut);
            else left.Add(new ShortStretch(from, to));
        }

        return (Intro(bars, sung), cuts, left);
    }

    /// <summary>Gaps of at least <see cref="MinStretchSeconds"/> between one word's end and the next
    /// word's start. Not the wait before the first word: that is the intro's.</summary>
    private static IEnumerable<(double From, double To)> Stretches(IReadOnlyList<(double Start, double End)> sung)
    {
        var lastEnd = 0.0;

        foreach (var (start, end) in sung.OrderBy(span => span.Start))
        {
            if (lastEnd > 0 && start - lastEnd >= MinStretchSeconds) yield return (lastEnd, start);
            lastEnd = Math.Max(lastEnd, end);
        }
    }

    /// <summary>The longest jump inside the stretch whose seam matches and keeps the level, if any.</summary>
    private static ShortCut? Jump(IReadOnlyList<double> bars, IReadOnlyList<BarFeatures> features, double from, double to)
    {
        var first = FirstBarAtOrAfter(bars, from);
        if (first < 0) return null;

        var entry = FirstBarAtOrAfter(bars, to);
        if (entry < 0) entry = bars.Count - 1;

        int lo = Math.Max(first + KeepAfterBars, 1), hi = entry - LeadInBars;
        var last = Math.Min(hi, features.Count - 1);

        (double Saves, double Match, int Cut, int Land, double Level)? best = null;

        for (var cut = lo; cut < hi; cut++)
        {
            for (var land = cut + MinSaveBars; land <= last; land++)
            {
                var match = SeamMatch(features, cut, land);
                var level = Decibels(features[land].Rms) - Decibels(features[cut - 1].Rms);
                if (match < MinMatch || Math.Abs(level) > MaxLevelStepDb) continue;

                var saves = bars[land] - bars[cut];
                if (best is not { } b || saves > b.Saves || (saves == b.Saves && match > b.Match))
                    best = (saves, match, cut, land, level);
            }
        }

        return best is { } pick
            ? new ShortCut(bars[pick.Cut], bars[pick.Land], Math.Round(pick.Match, 3), Math.Round(pick.Level, 2))
            : null;
    }

    /// <summary>Starts <see cref="IntroBars"/> before the first word, when that trims at least
    /// <see cref="MinSaveBars"/> bars.</summary>
    private static ShortIntro? Intro(IReadOnlyList<double> bars, IReadOnlyList<(double Start, double End)> sung)
    {
        // A little early still counts: a bar written a hair after the word is that word's bar.
        var entry = FirstBarAtOrAfter(bars, sung.Min(span => span.Start) - 0.05);
        var start = entry - IntroBars;

        return entry >= 0 && start >= MinSaveBars ? new ShortIntro(bars[start]) : null;
    }

    /// <summary>How alike the bars around <paramref name="cut"/> are to those around
    /// <paramref name="land"/>: what played before the cut against what would have played before the
    /// landing, and likewise after.</summary>
    private static double SeamMatch(IReadOnlyList<BarFeatures> features, int cut, int land)
    {
        double total = 0;
        var count = 0;

        for (var k = -ContextBars; k < ContextBars; k++)
        {
            int i = cut + k, j = land + k;
            if (i < 0 || j < 0 || i >= features.Count || j >= features.Count) continue;

            total += BarMatch(features[i], features[j]);
            count++;
        }

        return count > 0 ? total / count : 0;
    }

    /// <summary>55% chords, 25% rhythm, 20% loudness.</summary>
    private static double BarMatch(BarFeatures a, BarFeatures b)
    {
        var loudness = 1 - Math.Abs(a.Rms - b.Rms) / Math.Max(Math.Max(a.Rms, b.Rms), 1e-9);
        return 0.55 * Dot(a.Chroma, b.Chroma) + 0.25 * Dot(a.Rhythm, b.Rhythm) + 0.20 * loudness;
    }

    private static double Dot(double[] a, double[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    private static double Decibels(double rms) => 20 * Math.Log10(rms + 1e-9);

    private static int FirstBarAtOrAfter(IReadOnlyList<double> bars, double seconds)
    {
        for (var i = 0; i < bars.Count; i++)
            if (bars[i] >= seconds) return i;

        return -1;
    }

    /// <summary>Every syllable's start and end, in song order.</summary>
    public static IReadOnlyList<(double Start, double End)> Sung(TimedLyrics lyrics)
        => [.. lyrics.Pages.SelectMany(page => page.Lines).SelectMany(line => line.Syllables)
            .Select(syllable => (syllable.StartSeconds, syllable.EndSeconds))
            .OrderBy(span => span.StartSeconds)];
}
