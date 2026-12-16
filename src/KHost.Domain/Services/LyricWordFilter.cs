using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KHost.Abstractions.Models;

namespace KHost.Domain.Services;

/// <summary>Replaces listed words in a song's timed lyrics: a venue's filter for slurs and anything
/// else it would rather the room did not read.</summary>
/// <remarks>Applied once where the screen and the burn-in both read the words
/// (<see cref="TimedLyricsService"/>), so both show the same thing and no display knows it exists.
/// <para><b>Fuzzy, but not too fuzzy.</b> A listed word matches a sung word <i>whole</i>, whatever its
/// case or accents, written with stretched letters (<c>niiigga</c>), look-alike characters
/// (<c>n1gga</c>, <c>f@g</c>, <c>a$$</c>) or punctuation inside it (<c>n-i-g-g-a</c>), and as a plural
/// or possessive (<c>-s</c>, <c>-z</c>, <c>'s</c>; <c>-es</c> only after s, x, z or h, so a listed
/// <c>spic</c> never takes <c>spices</c>). It never matches part of another word (<c>ass</c> leaves
/// <c>class</c> alone; <c>nigger</c> leaves <c>Niger</c> alone) and allows no misspelling beyond the
/// above: a near miss is a different word. A leading or trailing <c>*</c> on the listed word is the
/// one way to take more: any start (<c>*fucker</c> finds <c>motherfucker</c>) or any ending
/// (<c>fuck*</c> finds <c>fucking</c>).</para>
/// <para>The replacement takes the sung word's case (all capitals, or a capital first letter) and is
/// spread across the syllables the word was sung in, so the chase still runs along it; spacing and
/// punctuation around the word stay where they were, and no time moves.</para></remarks>
public static class LyricWordFilter
{
    /// <summary>What a blank replacement shows, one per character of the sung word.</summary>
    public const char Mask = '*';

    /// <summary>A sung word: a run of anything but spacing.</summary>
    private static readonly Regex Token = new(@"\S+", RegexOptions.CultureInvariant);

    // Characters written in place of a letter. Digits and symbols only stand for one inside a word
    // that also has letters, so a sung "4" or "!" alone is never a match.
    private static readonly Dictionary<char, char> LookAlikes = new()
    {
        ['0'] = 'o', ['1'] = 'i', ['!'] = 'i', ['|'] = 'i', ['3'] = 'e',
        ['4'] = 'a', ['@'] = 'a', ['$'] = 's', ['5'] = 's', ['7'] = 't',
    };

    /// <summary>The list a venue that has never saved its own gets: slurs whose every common use is
    /// the slur, so a filter that is on never changes an innocent line.</summary>
    /// <remarks>Picked from the racial, religious and LGBTQ entries of dsojevic/profanity-list
    /// (MIT; THIRD-PARTY-NOTICES.md), leaving out words with an everyday meaning a song is likelier
    /// to use (coon, chink, honky, pansy, sissy, poof, negro), phrases, and lesbo and shemale, left
    /// for a venue to add. Plurals need no row of their own. A venue adds or removes rows in Edit
    /// Venue; blank replacements mask.</remarks>
    private static readonly string[] BuiltInList =
    [
        "nigger", "nigga", "niggah", "nigguh", "nignog", "sandnigger", "darkie", "darky", "jigaboo",
        "spearchucker", "kike", "spic", "spick", "wetback", "beaner", "gook", "zipperhead", "slanteye",
        "paki", "raghead", "towelhead", "wigger", "faggot", "fag", "dyke", "tranny",
    ];

    /// <summary>A fresh copy of the built-in list, for a venue with none of its own.</summary>
    public static List<LyricWordReplacement> BuiltIn()
        => [.. BuiltInList.Select(word => new LyricWordReplacement { Word = word })];

    /// <summary>The words <paramref name="settings"/> replaces: its own list, or the built-in one
    /// for a venue that never saved one. Read whether or not the filter is on.</summary>
    public static IReadOnlyList<LyricWordReplacement> WordsOf(Venue.VenueSettings settings)
        => settings.LyricWordReplacements?.Words ?? (IReadOnlyList<LyricWordReplacement>)BuiltIn();

    /// <summary>Whether <paramref name="words"/> is the built-in list, row for row: a venue saving
    /// it keeps following the built-in one.</summary>
    public static bool IsBuiltIn(IReadOnlyList<LyricWordReplacement> words)
        => words.Count == BuiltInList.Length
           && words.Select((w, i) => w.Word == BuiltInList[i] && string.IsNullOrEmpty(w.Replacement)).All(same => same);

    /// <summary>The words of <paramref name="lyrics"/> with every listed word replaced; the same
    /// instance when nothing matched.</summary>
    public static TimedLyrics Apply(TimedLyrics lyrics, IReadOnlyList<LyricWordReplacement> words)
    {
        var matchers = Compile(words);
        if (matchers.Count == 0) return lyrics;

        var changed = false;
        var pages = lyrics.Pages.Select(page =>
        {
            var lines = page.Lines.Select(line =>
            {
                var filtered = Filter(line, matchers);
                changed |= !ReferenceEquals(filtered, line);
                return filtered;
            }).ToList();

            return lines.SequenceEqual(page.Lines, ReferenceEqualityComparer.Instance) ? page : page with { Lines = lines };
        }).ToList();

        return changed ? lyrics with { Pages = pages } : lyrics;
    }

    /// <summary>What a single sung word reads as after the filter, or null when no listed word
    /// matches it. The word's surrounding punctuation is kept.</summary>
    public static string? Replace(string sungWord, IReadOnlyList<LyricWordReplacement> words)
    {
        var matchers = Compile(words);
        if (FindCore(sungWord, 0) is not var (start, length)) return null;

        var core = sungWord.Substring(start, length);
        return ReplacementFor(core, matchers) is { } replacement
            ? string.Concat(sungWord.AsSpan(0, start), replacement, sungWord.AsSpan(start + length))
            : null;
    }

    private static LyricLine Filter(LyricLine line, IReadOnlyList<Matcher> matchers)
    {
        if (line.Syllables.Count == 0) return line;

        var text = string.Concat(line.Syllables.Select(s => s.Text));

        // Which syllable each character of the line belongs to.
        var owner = new int[text.Length];
        for (int s = 0, at = 0; s < line.Syllables.Count; s++)
            for (var c = 0; c < line.Syllables[s].Text.Length; c++)
                owner[at++] = s;

        var edits = new List<Edit>();
        foreach (Match token in Token.Matches(text))
        {
            if (FindCore(token.Value, token.Index) is not var (start, length)) continue;
            if (ReplacementFor(text.Substring(start, length), matchers) is { } replacement)
                edits.Add(new Edit(start, length, replacement));
        }

        if (edits.Count == 0) return line;

        // Each syllable's share of each replacement, keyed by where its part of the word starts.
        var chunks = new Dictionary<int, string>();
        foreach (var edit in edits)
        {
            var parts = Enumerable.Range(edit.Start, edit.Length).GroupBy(p => owner[p]).Select(g => (First: g.First(), Count: g.Count())).ToList();
            var shares = Shares(parts.Select(p => p.Count).ToList(), edit.Replacement.Length);
            for (int i = 0, taken = 0; i < parts.Count; taken += shares[i], i++)
                chunks[parts[i].First] = edit.Replacement.Substring(taken, shares[i]);
        }

        var syllables = new List<LyricSyllable>(line.Syllables.Count);
        for (int s = 0, at = 0; s < line.Syllables.Count; s++)
        {
            var syllable = line.Syllables[s];
            var built = new StringBuilder(syllable.Text.Length);

            for (var c = 0; c < syllable.Text.Length; c++, at++)
            {
                if (chunks.TryGetValue(at, out var chunk)) built.Append(chunk);
                else if (!edits.Any(e => at >= e.Start && at < e.Start + e.Length)) built.Append(text[at]);
            }

            var rebuilt = built.ToString();
            syllables.Add(rebuilt == syllable.Text ? syllable : syllable with { Text = rebuilt });
        }

        return line with { Syllables = syllables };
    }

    /// <summary>How many of <paramref name="total"/> characters each part gets, in proportion to its
    /// size: at least one each while there are enough to go round, so no syllable of the word goes
    /// blank and the chase runs along all of it.</summary>
    private static int[] Shares(IReadOnlyList<int> sizes, int total)
    {
        var shares = new int[sizes.Count];
        var spare = total;

        if (total >= sizes.Count)
        {
            Array.Fill(shares, 1);
            spare -= sizes.Count;
        }

        double whole = sizes.Sum(), running = 0;
        var given = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            running += sizes[i];
            var upTo = (int)Math.Round(running / whole * spare, MidpointRounding.AwayFromZero);
            shares[i] += upTo - given;
            given = upTo;
        }

        return shares;
    }

    /// <summary>Where the word itself sits inside a token, without the punctuation round it.</summary>
    private static (int Start, int Length)? FindCore(string token, int offset)
    {
        int first = 0, last = token.Length - 1;
        while (first <= last && !IsCoreEdge(token[first])) first++;
        while (last >= first && !IsCoreEdge(token[last])) last--;

        return first > last ? null : (offset + first, last - first + 1);
    }

    // $ and @ may start or end a word written in look-alikes (a$$, @ss); ! and | only stand for a
    // letter inside one, since a sung word so often ends in "!".
    private static bool IsCoreEdge(char c) => char.IsLetterOrDigit(c) || c is '$' or '@';

    private static string? ReplacementFor(string core, IReadOnlyList<Matcher> matchers)
    {
        var folded = Fold(core);

        // A run of digits and symbols is not a word, even one that reads as letters.
        if (!core.Any(char.IsLetter) || folded.Length == 0) return null;

        foreach (var matcher in matchers)
            if (matcher.Pattern.IsMatch(folded))
                return InCaseOf(core, matcher.Replacement.Length > 0 ? matcher.Replacement : new string(Mask, core.Length));

        return null;
    }

    /// <summary>The replacement in the sung word's case: all capitals for a word sung in capitals,
    /// a capital first letter for one that starts with one, as written otherwise.</summary>
    private static string InCaseOf(string core, string replacement)
    {
        var letters = core.Where(char.IsLetter).ToList();

        if (letters.Count > 1 && letters.All(char.IsUpper))
            return replacement.ToUpperInvariant();

        if (letters.Count > 0 && char.IsUpper(letters[0]) && replacement.Length > 0)
            return char.ToUpperInvariant(replacement[0]) + replacement[1..];

        return replacement;
    }

    /// <summary>Lower case, accents off, look-alikes read as their letter, and nothing but letters.</summary>
    private static string Fold(string text)
    {
        var built = new StringBuilder(text.Length);

        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;

            var letter = LookAlikes.TryGetValue(c, out var stood) ? stood : char.ToLowerInvariant(c);
            if (char.IsLetter(letter)) built.Append(letter);
        }

        return built.ToString();
    }

    private static List<Matcher> Compile(IReadOnlyList<LyricWordReplacement> words)
    {
        var matchers = new List<Matcher>(words.Count);

        foreach (var row in words)
        {
            var word = row.Word.Trim();

            // One word per row: a phrase is never one sung word, so it would never match.
            if (word.Length == 0 || word.Any(char.IsWhiteSpace)) continue;

            var anyStart = word.StartsWith('*');
            var anyEnd = word.EndsWith('*');
            var letters = Fold(word.Trim('*'));
            if (letters.Length == 0) continue;

            // Every letter may be stretched; the listed word's own doubled letters must still be there.
            var body = string.Concat(letters.Select(c => Regex.Escape(c.ToString()) + "+"));
            var ending = anyEnd ? @"\p{L}*" : letters[^1] is 's' or 'x' or 'z' or 'h' ? "(?:es|s|z)?" : "(?:s|z)?";
            var pattern = new Regex($"^{(anyStart ? @"\p{L}*" : "")}{body}{ending}$", RegexOptions.CultureInvariant);

            matchers.Add(new Matcher(pattern, row.Replacement.Trim()));
        }

        return matchers;
    }

    private sealed record Matcher(Regex Pattern, string Replacement);

    private readonly record struct Edit(int Start, int Length, string Replacement);
}
