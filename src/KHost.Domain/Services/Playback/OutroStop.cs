using KHost.Abstractions.Models;
using KHost.Common.Lyrics;

namespace KHost.Domain.Services.Playback;

/// <summary>When a song is stopped for having run on past its words: the App Setting's number of
/// seconds after the last sung word, after which the ordinary stop (and its fade) ends the turn.</summary>
/// <remarks>Read from the same timing the screen draws, the lyrics offset included, so the outro the
/// room sees and the one this counts from start together.</remarks>
public static class OutroStop
{
    /// <summary>The longest wait the setting offers.</summary>
    public const int MaxSeconds = 10;

    /// <summary>Where the last sung word ends, or null when nothing in the timing is sung.</summary>
    public static TimeSpan? LastWordEnd(TimedLyrics? lyrics)
        => lyrics is not null && LyricLanes.SungSpansAsOneLane(lyrics) is { } sung
            ? TimeSpan.FromSeconds(sung.Spans[^1].EndSeconds)
            : null;

    /// <summary>The song position to stop at, or null for none: the setting is off, or the song has
    /// no sung words to count from.</summary>
    public static TimeSpan? StopAt(TimeSpan? lastWordEnd, int seconds)
        => seconds > 0 && lastWordEnd is { } end
            ? end + TimeSpan.FromSeconds(Math.Min(seconds, MaxSeconds))
            : null;
}
