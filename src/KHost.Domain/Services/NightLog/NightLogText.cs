using KHost.Common.Chronography;
using KHost.Common.Monetary;
using KHost.DataAccess.Models;

namespace KHost.Domain.Services.NightLog;

/// <summary>The Night log's filter chips: which kind of thing an event is.</summary>
public enum NightLogCategory
{
    Songs = 0,
    Queue = 1,
    Singers = 2,
    Tips = 3,
    BreakMusicAndAds = 4,
    Show = 5,
    Problems = 6,
}

/// <summary>How a night log event reads: one line, and an optional second one under it.</summary>
public sealed record NightLogLine(string Text, string? Detail);

/// <summary>The words for each <see cref="NightEvent"/>, shared by the console and the export so
/// both say the same thing.</summary>
public static class NightLogText
{
    public static NightLogCategory CategoryOf(NightEventKind kind) => kind switch
    {
        NightEventKind.SongSung or NightEventKind.SongStopped => NightLogCategory.Songs,
        NightEventKind.SongQueued or NightEventKind.SongRemoved or NightEventKind.SongMoved
            or NightEventKind.SingerMovedUp or NightEventKind.SingerMovedDown or NightEventKind.QueueCleared
            or NightEventKind.SingerSkipped => NightLogCategory.Queue,
        NightEventKind.SingerJoined or NightEventKind.SingerLeft or NightEventKind.SingerRemovedIdle => NightLogCategory.Singers,
        NightEventKind.Tip or NightEventKind.MovedUpForTip => NightLogCategory.Tips,
        NightEventKind.BreakMusicTrack or NightEventKind.AdPlayed => NightLogCategory.BreakMusicAndAds,
        NightEventKind.DownloadFailed or NightEventKind.LoadFailed => NightLogCategory.Problems,
        _ => NightLogCategory.Show,
    };

    public static string LabelOf(NightLogCategory category) => category switch
    {
        NightLogCategory.Songs => "Songs",
        NightLogCategory.Queue => "Queue",
        NightLogCategory.Singers => "Singers",
        NightLogCategory.Tips => "Tips",
        NightLogCategory.BreakMusicAndAds => "Break music & ads",
        NightLogCategory.Show => "Show",
        _ => "Problems",
    };

    /// <summary>The Bootstrap icon for a category.</summary>
    public static string IconOf(NightLogCategory category) => category switch
    {
        NightLogCategory.Songs => "music-note",
        NightLogCategory.Queue => "list-ol",
        NightLogCategory.Singers => "person",
        NightLogCategory.Tips => "coin",
        NightLogCategory.BreakMusicAndAds => "music-note-beamed",
        NightLogCategory.Show => "flag",
        _ => "exclamation-triangle",
    };

    public static NightLogLine Describe(NightEvent e)
    {
        var song = Song(e);

        return e.Kind switch
        {
            NightEventKind.AppStarted => new("KHost started", null),
            NightEventKind.VenueSelected => new(e.Note is { Length: > 0 } venue ? $"Venue: {venue}" : "Venue cleared", null),
            NightEventKind.SingerJoined => new("Joined the queue", e.Note),
            NightEventKind.SingerLeft => new("Left the queue", null),
            NightEventKind.SingerRemovedIdle => new("Removed for having no songs", e.Note),
            NightEventKind.SongQueued => new($"Added {song}", e.Note),
            NightEventKind.SongRemoved => new($"Removed {song}", null),
            NightEventKind.SongMoved => new($"Got {song}", e.Note),
            NightEventKind.SingerMovedUp => new($"Moved up {Places(e.Places ?? 1)}", null),
            NightEventKind.SingerMovedDown => new("Moved down", null),
            NightEventKind.SongSung => new($"Sang {song}", Join(Played(e), Waited(e), e.Note)),
            NightEventKind.SongStopped => (e.PlayedSeconds ?? 0) <= 0
                ? new($"Stopped {song} before it started", e.Note)
                : new($"Stopped {song} early", Join(Played(e), Waited(e), e.Note)),
            NightEventKind.Tip => new($"Tipped {Money(e)}", e.Note),
            NightEventKind.MovedUpForTip => new("Moved up for a tip", Join(Money(e), e.Places is { } places ? $"up {Places(places)}" : null)),
            NightEventKind.BreakMusicTrack => new($"Break music: {song}", e.Note),
            NightEventKind.AdPlayed => new($"Ad: {e.SongTitle ?? "untitled"}", null),
            NightEventKind.SignupsLocked => new("Remote sign-ups locked", null),
            NightEventKind.SignupsOpened => new("Remote sign-ups opened", null),
            NightEventKind.DownloadFailed => new($"{song} didn't download", e.Note),
            NightEventKind.LoadFailed => new($"{song} wouldn't load", e.Note),
            NightEventKind.QueueCleared => new("Queue cleared", null),
            NightEventKind.SingerSkipped => new($"Skipped ({Ordinal(e.Places ?? 1)} skip)", e.Note),
            _ => new(e.Kind.ToString(), e.Note),
        };
    }

    /// <summary>“Title” – Artist, or a stand-in when the song is unknown.</summary>
    public static string Song(NightEvent e)
    {
        if (string.IsNullOrWhiteSpace(e.SongTitle)) return "a song";

        return string.IsNullOrWhiteSpace(e.SongArtist) ? $"“{e.SongTitle}”" : $"“{e.SongTitle}” – {e.SongArtist}";
    }

    /// <summary>3:52, or 1:40 of 6:12 for a song stopped early.</summary>
    public static string? Played(NightEvent e)
    {
        if (e.PlayedSeconds is not { } played) return null;

        var text = TimeSpan.FromSeconds(played).ToShortMinutesAndSeconds();

        return e.Kind == NightEventKind.SongStopped && e.SongSeconds is { } length && length > played
            ? $"{text} of {TimeSpan.FromSeconds(length).ToShortMinutesAndSeconds()}"
            : text;
    }

    public static string? Waited(NightEvent e)
        => e.WaitSeconds is { } wait ? $"waited {Minutes(wait)}" : null;

    /// <summary>Whole minutes, rounded; under a minute reads as such.</summary>
    public static string Minutes(int seconds)
    {
        var minutes = (int)Math.Round(seconds / 60.0, MidpointRounding.AwayFromZero);

        return minutes < 1 ? "under a minute" : minutes == 1 ? "1 min" : $"{minutes} min";
    }

    /// <summary>1 h 05 min, or 49 min under an hour.</summary>
    public static string HoursAndMinutes(TimeSpan span)
    {
        var minutes = (int)Math.Round(span.TotalMinutes, MidpointRounding.AwayFromZero);

        return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00} min";
    }

    private static string? Money(NightEvent e) => e.AmountInCents is { } cents ? cents.CentsToCurrencyString() : null;

    private static string Places(int places) => places == 1 ? "1 place" : $"{places} places";

    private static string? Join(params string?[] parts)
    {
        var shown = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

        return shown.Count == 0 ? null : string.Join(" · ", shown);
    }

    /// <summary>1st, 2nd, 3rd, 4th, 11th, 21st…</summary>
    public static string Ordinal(int n) => n + ((n % 100) is 11 or 12 or 13 ? "th" : (n % 10) switch
    {
        1 => "st",
        2 => "nd",
        3 => "rd",
        _ => "th",
    });
}
