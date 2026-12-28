namespace KHost.Abstractions.Models;

/// <summary>A venue's list of words to replace in a song's timed lyrics, kept on
/// <see cref="Venue.VenueSettings.LyricWordReplacements"/>.</summary>
/// <remarks>Read only while <see cref="Venue.VenueSettings.LyricWordFilterEnabled"/> is on. A venue
/// that has never saved a list has none here and uses the host's built-in one.</remarks>
public sealed class LyricWordReplacements
{
    /// <summary>The words, in the order the host listed them; the first that matches a sung word wins.</summary>
    public List<LyricWordReplacement> Words { get; set; } = [];

    /// <summary>An independent copy, words included; changing one never affects the other.</summary>
    public LyricWordReplacements Clone() => new()
    {
        Words = [.. Words.Select(w => new LyricWordReplacement { Word = w.Word, Replacement = w.Replacement })],
    };
}

/// <summary>One word to replace in the lyrics, and what goes in its place.</summary>
public sealed class LyricWordReplacement
{
    /// <summary>The word to find: one word, matched whole, whatever its case or accents, spelled with
    /// stretched letters or look-alike characters (<c>daaamn</c>, <c>d4mn</c>), and as a plural or
    /// possessive. A leading or trailing <c>*</c> also takes any start or ending (<c>damn*</c> finds
    /// <c>damned</c>).</summary>
    public string Word { get; set; } = "";

    /// <summary>What is shown instead, in the sung word's case. Blank masks the word with
    /// <c>*</c>, one per letter.</summary>
    public string Replacement { get; set; } = "";
}
