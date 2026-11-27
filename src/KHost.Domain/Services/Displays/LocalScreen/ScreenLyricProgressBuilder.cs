using KHost.Abstractions.Models;
using KHost.Common.Lyrics;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>The venue's <see cref="LyricProgress"/> for one song, worked out from the same words the
/// screen draws, so the bars and the outro move with every adjustment the words get.</summary>
internal static class ScreenLyricProgressBuilder
{
    /// <summary>What to send beside <paramref name="lyrics"/>, or null for nothing.</summary>
    /// <remarks>Null when the venue has it off, when nothing in the words is sung (there is no last
    /// word to count from), and for bars when the song's length is unknown, since a timeline needs
    /// both ends. The song's length is the library's, else the timing's own.</remarks>
    internal static ScreenLyricProgress? Build(Venue.VenueSettings? settings, TimedLyrics? lyrics, Media media)
    {
        if (settings is not { LyricProgress: LyricProgress.Outro or LyricProgress.Bars } || lyrics is null)
            return null;

        if (LyricLanes.SungSpansAsOneLane(lyrics) is not { } sung)
            return null;

        var duration = DurationOf(media, lyrics);
        if (settings.LyricProgress == LyricProgress.Bars && duration is null)
            return null;

        return new ScreenLyricProgress
        {
            Mode = settings.LyricProgress,
            Position = settings.LyricProgressPosition,
            Size = settings.LyricProgressSize ?? LyricProgressSize.Medium,
            LastWordSeconds = sung.Spans[^1].EndSeconds,
            DurationSeconds = duration,
            Lanes = settings.LyricProgress == LyricProgress.Bars
                ? [.. LyricLanes.SungSpansByVoice(lyrics).Select(ToScreen)]
                : [],
        };
    }

    private static double? DurationOf(Media media, TimedLyrics lyrics)
    {
        if (media.Duration is { TotalSeconds: > 0 } duration) return duration.TotalSeconds;

        return lyrics.DurationSeconds > 0 ? lyrics.DurationSeconds : null;
    }

    private static ScreenLyricLane ToScreen(LyricLane lane) => new(
        lane.Color is { } c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : null,
        [.. lane.Spans.Select(span => new ScreenSungSpan(span.StartSeconds, span.EndSeconds))]);
}
