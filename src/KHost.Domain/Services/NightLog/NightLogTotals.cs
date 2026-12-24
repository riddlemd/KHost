using KHost.DataAccess.Models;

namespace KHost.Domain.Services.NightLog;

/// <summary>The figures across the top of the Night log, worked out from the night's events.</summary>
/// <param name="StartedAt">The first event tonight, UTC; null with none.</param>
/// <param name="SongsSung">Turns that ended, stopped ones included: the count each singer's row shows.</param>
/// <param name="Singers">Everyone who joined, queued, sang or was tipped.</param>
/// <param name="FirstTimers">Singers who joined having never sung before.</param>
/// <param name="Singing">Time songs played, stopped ones included.</param>
/// <param name="AverageWait">From queued to started, over the songs sung; null with none.</param>
/// <param name="Stopped">Songs stopped early.</param>
/// <param name="TipsInCents">Tips entered.</param>
public sealed record NightLogTotals(
    DateTime? StartedAt,
    int SongsSung,
    int Singers,
    int FirstTimers,
    TimeSpan Singing,
    TimeSpan? AverageWait,
    int Stopped,
    int TipsInCents)
{
    /// <summary>The length of a bar in <see cref="SongsPerSlot"/>.</summary>
    public static readonly TimeSpan Slot = TimeSpan.FromMinutes(15);

    public static NightLogTotals From(IReadOnlyList<NightEvent> events)
    {
        var sung = events.Where(e => e.Kind == NightEventKind.SongSung).ToList();
        var stopped = events.Where(e => e.Kind == NightEventKind.SongStopped).ToList();
        var waits = sung.Where(e => e.WaitSeconds is not null).Select(e => e.WaitSeconds!.Value).ToList();

        var singers = events
            .Where(e => e.SingerId is not null && e.Kind is NightEventKind.SingerJoined or NightEventKind.SongQueued
                or NightEventKind.SongSung or NightEventKind.SongStopped or NightEventKind.Tip)
            .Select(e => e.SingerId!.Value)
            .Distinct()
            .Count();

        var firstTimers = events
            .Where(e => e.Kind == NightEventKind.SingerJoined && e.FirstTime && e.SingerId is not null)
            .Select(e => e.SingerId!.Value)
            .Distinct()
            .Count();

        return new NightLogTotals(
            events.Count == 0 ? null : events.Min(e => e.OccurredAt),
            sung.Count + stopped.Count,
            singers,
            firstTimers,
            TimeSpan.FromSeconds(sung.Concat(stopped).Sum(e => e.PlayedSeconds ?? 0)),
            waits.Count == 0 ? null : TimeSpan.FromSeconds(waits.Average()),
            stopped.Count(e => (e.PlayedSeconds ?? 0) > 0),
            events.Where(e => e.Kind == NightEventKind.Tip).Sum(e => e.AmountInCents ?? 0));
    }

    /// <summary>Songs sung in each <see cref="Slot"/> from <paramref name="from"/> to
    /// <paramref name="to"/>, by when each started; the last slot may be part of one.</summary>
    public static IReadOnlyList<int> SongsPerSlot(IReadOnlyList<NightEvent> events, DateTime from, DateTime to)
    {
        if (to <= from) return [];

        var slots = new int[(int)Math.Ceiling((to - from) / Slot)];

        foreach (var e in events.Where(e => e.Kind == NightEventKind.SongSung))
        {
            var index = (int)Math.Floor((e.OccurredAt - from) / Slot);
            if (index >= 0 && index < slots.Length)
                slots[index]++;
        }

        return slots;
    }
}

/// <summary>Whether a song that ended counts as sung or as stopped early.</summary>
public static class NightLogRules
{
    /// <summary>How close to the end a stop still counts as the song sung: the host often stops
    /// one in its outro.</summary>
    public const double NearlyAllOfIt = 0.9;

    /// <param name="ranToTheEnd">The song played out by itself.</param>
    /// <param name="stoppedAfterLastLyric">The venue's "stop after the last lyric" ended it.</param>
    /// <param name="reached">How far it got.</param>
    /// <param name="lastWordEnd">When its last word ends, when known.</param>
    /// <param name="length">The song's length, when known.</param>
    public static bool WasSung(bool ranToTheEnd, bool stoppedAfterLastLyric, TimeSpan reached, TimeSpan? lastWordEnd, TimeSpan? length)
    {
        if (ranToTheEnd || stoppedAfterLastLyric) return true;

        if (lastWordEnd is { } lastWord && lastWord > TimeSpan.Zero && reached >= lastWord) return true;

        return length is { } full && full > TimeSpan.Zero && reached >= full * NearlyAllOfIt;
    }
}
