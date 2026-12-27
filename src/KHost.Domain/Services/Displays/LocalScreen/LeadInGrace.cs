using KHost.Abstractions.Models;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>How long a screen holds a song back before its start, so a singer whose words begin
/// almost at once is led in rather than rushed: the selected venue's "Lead-in grace"
/// (<see cref="Venue.VenueSettings.LeadInGraceSeconds"/>).</summary>
/// <remarks>Domain, not Common: only this host's own screen holds a song back, so a shared helper
/// would publish a rule nothing outside the host could apply.</remarks>
public static class LeadInGrace
{
    /// <summary>The longest grace honoured, whatever a hand-edited setting says.</summary>
    public const double MaxSeconds = 10;

    /// <summary>The graces Edit Venue offers, off first, ending at the longest honoured.</summary>
    public static readonly IReadOnlyList<int> Choices = [0, 5, (int)MaxSeconds];

    /// <summary>The grace <paramref name="settings"/> give, in seconds: their own held within zero (off)
    /// and <see cref="MaxSeconds"/>; none with no venue.</summary>
    public static int Of(Venue.VenueSettings? settings) => Honoured(settings?.LeadInGraceSeconds ?? 0);

    /// <summary>Held within zero (off) and <see cref="MaxSeconds"/>, as a song honours it.</summary>
    public static int Honoured(int seconds) => Math.Clamp(seconds, 0, (int)MaxSeconds);

    /// <summary>The longest offered grace no longer than <paramref name="seconds"/>, so a hand-edited
    /// value shows as one of the choices; anything under the first is off.</summary>
    public static int NearestChoice(int seconds) => Choices.LastOrDefault(choice => choice <= seconds);

    /// <summary>Seconds to hold before the song's zero: the grace less the run-up the song already
    /// has before its first words, and never less than zero.</summary>
    /// <remarks>Zero for a song with no timing or no pages, since only words the screen draws
    /// itself are held for. The first words are the earliest syllable, or the first page where
    /// the timing has no syllables at all.</remarks>
    public static double PreRollSeconds(TimedLyrics? lyrics, double graceSeconds)
    {
        if (lyrics is not { Pages.Count: > 0 }) return 0;

        var grace = Math.Min(graceSeconds, MaxSeconds);

        return Math.Max(0, grace - Math.Max(0, FirstWordsSeconds(lyrics)));
    }

    private static double FirstWordsSeconds(TimedLyrics lyrics)
    {
        var syllables = lyrics.Pages
            .SelectMany(page => page.Lines)
            .SelectMany(line => line.Syllables)
            .Select(syllable => syllable.StartSeconds)
            .ToList();

        return syllables.Count > 0 ? syllables.Min() : lyrics.Pages.Min(page => page.ShowFromSeconds);
    }
}
