using KHost.Abstractions.Models;

namespace KHost.Common.Display;

/// <summary>The words a venue's marquee says, composed the way the venue's settings describe them.</summary>
/// <remarks>For a display that draws a marquee: the venue's settings say what the band carries, and
/// <see cref="KHost.Abstractions.Services.IUpNextService"/> says who. How it looks and when it is
/// drawn stay the display's.</remarks>
public static class MarqueeText
{
    /// <summary>The entry a venue gets when it has written no wording of its own.</summary>
    public const string DefaultEntryFormat = "{position}. {song} - {singer}";

    /// <summary>The entry for a singer with no song queued, when the venue has written none: the
    /// default entry without its song, so their place in the queue still shows.</summary>
    public const string DefaultNoSongFormat = "{position}. {singer}";

    /// <summary>The tag for how many singers are in the queue. The message's only: an entry repeats
    /// for every upcoming singer, so a count there would repeat with it.</summary>
    public const string SingersTag = "{singers-count}";

    /// <summary>The tag for how many songs the queue's singers have waiting. The message's only, like
    /// <see cref="SingersTag"/>.</summary>
    public const string SongsTag = "{songs-count}";

    /// <summary>The tag for the host picked tonight. The message's only, like <see cref="SingersTag"/>;
    /// with no host picked it says nothing.</summary>
    public const string HostNameTag = "{host-name}";

    /// <summary>One upcoming turn as the band reads it, from the venue's
    /// <see cref="Venue.VenueSettings.MarqueeEntryFormat"/>.</summary>
    /// <param name="entry">The turn to name.</param>
    /// <param name="entryFormat">The venue's wording; null or blank uses
    /// <see cref="DefaultEntryFormat"/>.</param>
    /// <returns>The format with <c>{song}</c>, <c>{artist}</c>, <c>{singer}</c> and
    /// <c>{position}</c> replaced, matched without regard to case; a tag the format leaves out is
    /// simply not shown. A singer with nothing queued reads as <see cref="DefaultNoSongFormat"/>.</returns>
    public static string ComposeEntry(UpNextEntry entry, string? entryFormat)
        => ComposeEntry(entry, entryFormat, noSongFormat: null);

    /// <summary>One upcoming turn as the band reads it, with the venue's
    /// <see cref="Venue.VenueSettings.MarqueeNoSongFormat"/> for a singer with nothing queued.</summary>
    /// <param name="entry">The turn to name.</param>
    /// <param name="entryFormat">The venue's wording; null or blank uses <see cref="DefaultEntryFormat"/>.</param>
    /// <param name="noSongFormat">The venue's wording for a singer with no song; null or blank uses
    /// <see cref="DefaultNoSongFormat"/>. A song tag in it shows nothing.</param>
    public static string ComposeEntry(UpNextEntry entry, string? entryFormat, string? noSongFormat)
    {
        var format = FormatFor(entry, entryFormat, noSongFormat);

        return format
            .Replace("{song}", entry.Title ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{artist}", entry.Artist ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{singer}", entry.Singer, StringComparison.OrdinalIgnoreCase)
            .Replace("{position}", entry.Position.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The wording a turn uses: the venue's entry format for a singer with a song, its
    /// no-song format for one without, each falling back to its default when blank.</summary>
    public static string FormatFor(UpNextEntry entry, string? entryFormat, string? noSongFormat)
        => entry.Title is null
            ? string.IsNullOrWhiteSpace(noSongFormat) ? DefaultNoSongFormat : noSongFormat
            : string.IsNullOrWhiteSpace(entryFormat) ? DefaultEntryFormat : entryFormat;

    /// <summary>The venue's <see cref="Venue.VenueSettings.MarqueeMessage"/> as the band says it:
    /// one line, with <c>{singers-count}</c> read as how many singers are in the queue,
    /// <c>{songs-count}</c> as how many songs those singers have queued and <c>{host-name}</c> as the
    /// host picked tonight.</summary>
    /// <param name="message">The venue's message, as typed.</param>
    /// <param name="singersInQueue">How many singers are in the queue.</param>
    /// <param name="songsQueued">How many songs those singers have queued.</param>
    /// <param name="hostName">The picked host's name; null or blank (no host) leaves the tag out, and
    /// the space around it with it.</param>
    /// <returns>Null for a null or blank message, which means the band carries no message.</returns>
    public static string? ComposeMessage(string? message, int singersInQueue, int songsQueued, string? hostName = null)
    {
        var composed = CollapseToOneLine(message)?
            .Replace(SingersTag, singersInQueue.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace(SongsTag, songsQueued.ToString(), StringComparison.OrdinalIgnoreCase);

        if (composed is null || !composed.Contains(HostNameTag, StringComparison.OrdinalIgnoreCase))
            return composed;

        // Collapsed again: the name may carry its own breaks, and an empty one leaves a double space.
        return CollapseToOneLine(composed.Replace(HostNameTag, hostName ?? string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The venue's <see cref="Venue.VenueSettings.MarqueeMessage"/> as one line.</summary>
    /// <returns>Every run of whitespace, line breaks included, as one space, trimmed; null for a
    /// null or blank message, which means the band carries no message.</returns>
    public static string? CollapseToOneLine(string? message)
        => string.IsNullOrWhiteSpace(message)
            ? null
            : string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
