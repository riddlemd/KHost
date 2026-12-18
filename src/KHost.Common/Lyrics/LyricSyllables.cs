using System.Text.RegularExpressions;
using KHost.Abstractions.Models;

namespace KHost.Common.Lyrics;

/// <summary>Builds the syllables of a line whose timing names only when the line starts and ends.</summary>
public static partial class LyricSyllables
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spacing();

    [GeneratedRegex(@"(?<=\S)(?=\s)")]
    private static partial Regex BeforeEachSpace();

    /// <summary>One syllable per word, sharing <paramref name="startSeconds"/> to
    /// <paramref name="endSeconds"/> in proportion to each word's length, so the chase sweeps the
    /// line in the time it has rather than lighting it all at once.</summary>
    /// <param name="startSeconds">When the line's first word is sung.</param>
    /// <param name="endSeconds">When its last word ends; an end before the start is read as the start.</param>
    /// <param name="text">The line. Runs of spacing count as one space; spacing at either end is dropped.</param>
    /// <returns>Each word after the first carries the space before it, as
    /// <see cref="LyricSyllable.Text"/> asks; a lone mark (<c>-</c>) is a word like any other. Empty
    /// when the line has no words.</returns>
    public static IReadOnlyList<LyricSyllable> SpreadByLength(double startSeconds, double endSeconds, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var line = Spacing().Replace(text, " ").Trim();
        if (line.Length == 0) return [];

        var end = Math.Max(startSeconds, endSeconds);
        var words = BeforeEachSpace().Split(line);
        var weights = words.Select(word => word.Trim().Length).ToArray();
        var total = (double)weights.Sum();

        var syllables = new LyricSyllable[words.Length];
        var at = startSeconds;
        for (var i = 0; i < words.Length; i++)
        {
            // The last word ends exactly on the line's end, whatever the rounding before it.
            var until = i == words.Length - 1 ? end : at + (end - startSeconds) * weights[i] / total;
            syllables[i] = new LyricSyllable(at, until, words[i]);
            at = until;
        }

        return syllables;
    }
}
