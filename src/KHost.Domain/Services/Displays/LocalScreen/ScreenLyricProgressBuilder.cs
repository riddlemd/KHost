using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.Common.Lyrics;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>The venue's <see cref="LyricProgress"/> for one song, worked out from the same words the
/// screen draws, so the bars and the outro move with every adjustment the words get.</summary>
internal static class ScreenLyricProgressBuilder
{
    /// <summary>What to send beside <paramref name="lyrics"/>, or null for nothing.</summary>
    /// <remarks>Null when the venue has it off, when the layout places it nowhere or at no moment of a
    /// song, when nothing in the words is sung (there is no last word to count from), and for bars
    /// when the song's length is unknown, since a timeline needs both ends. The song's length is the
    /// library's, else the timing's own. <paramref name="layout"/> is the one on screen (a draft
    /// included); null reads the venue's own. Where the bar goes and how big is the layout's, sent
    /// apart in <c>SetScreenLayoutCommand</c>.</remarks>
    /// <param name="playedSeconds">How long the song plays when that is not its own length: a short
    /// version's, whose words are already on its short clock (Beta: short mode).</param>
    internal static ScreenLyricProgress? Build(Venue.VenueSettings? settings, TimedLyrics? lyrics, Media media, ScreenLayout? layout = null,
        double? playedSeconds = null)
    {
        if (settings is not { LyricProgress: LyricProgress.Outro or LyricProgress.Bars } || lyrics is null)
            return null;

        var placed = (layout ?? ScreenLayouts.Resolve(settings)).Find(ScreenItem.LyricProgress);
        if (placed.Slot == ScreenSlot.Off || (placed.Moments & ScreenMoments.Singing) == 0)
            return null;

        if (LyricLanes.SungSpansAsOneLane(lyrics) is not { } sung)
            return null;

        var duration = playedSeconds is > 0 ? playedSeconds : DurationOf(media, lyrics);
        if (settings.LyricProgress == LyricProgress.Bars && duration is null)
            return null;

        return new ScreenLyricProgress
        {
            Mode = settings.LyricProgress,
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
