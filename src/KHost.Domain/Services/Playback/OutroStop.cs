using KHost.Abstractions.Models;
using KHost.Common.Lyrics;

namespace KHost.Domain.Services.Playback;

/// <summary>When a song is stopped for having run on past its words: the venue's "Stop after the last
/// lyric" (<see cref="Venue.VenueSettings.OutroStopSeconds"/>), a number of seconds after the last sung
/// word, after which the ordinary stop (and its fade) ends the turn.</summary>
/// <remarks>Read from the same timing the screen draws, the lyrics offset included, so the outro the
/// room sees and the one this counts from start together.</remarks>
public static class OutroStop
{
    /// <summary>The longest wait the setting offers.</summary>
    public const int MaxSeconds = 10;

    /// <summary>What the toggle turns on before any seconds were ever chosen.</summary>
    public const int DefaultLastSeconds = 5;

    /// <summary>Off, then each whole second up to <see cref="MaxSeconds"/>.</summary>
    public static readonly IReadOnlyList<int> Choices = [.. Enumerable.Range(0, MaxSeconds + 1)];

    /// <summary>The seconds <paramref name="settings"/> stop after: held to the choices; zero is off,
    /// as is no venue.</summary>
    public static int Of(Venue.VenueSettings? settings)
        => Math.Clamp(settings?.OutroStopSeconds ?? 0, 0, MaxSeconds);

    /// <summary>The seconds turning it on brings back: the last used, never Off.</summary>
    public static int LastOf(Venue.VenueSettings? settings)
        => Math.Clamp(settings?.OutroStopLastSeconds ?? DefaultLastSeconds, 1, MaxSeconds);

    /// <summary>Sets <paramref name="seconds"/> (zero is off), remembering seconds in use as the ones to
    /// turn back on. Unset is stored for off and for the default, so an untouched venue stays empty.</summary>
    public static void Set(Venue.VenueSettings settings, int seconds)
    {
        var honoured = Math.Clamp(seconds, 0, MaxSeconds);
        settings.OutroStopSeconds = honoured == 0 ? null : honoured;

        if (honoured > 0)
            settings.OutroStopLastSeconds = honoured == DefaultLastSeconds ? null : honoured;
    }

    /// <summary>The dashboard toggle: on brings back the last seconds used, off keeps them for next time.</summary>
    public static void Turn(Venue.VenueSettings settings, bool on)
    {
        var seconds = Of(settings) > 0 ? Of(settings) : LastOf(settings);
        Set(settings, seconds);
        if (!on) settings.OutroStopSeconds = null;
    }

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
