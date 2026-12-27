using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;

namespace KHost.Domain.Services.NightLog;

/// <summary>When a singer last sang, and what.</summary>
/// <param name="EndedAtUtc">When their song ended; for history from before the night log, when that
/// turn was queued.</param>
/// <param name="VenueId">Where, when it was recorded.</param>
public sealed record LastSang(DateTime EndedAtUtc, string? Song, string? Artist, Guid? VenueId);

/// <summary>When a singer last sang, for the console's "how long ago" (the selected singer's header).
/// Host-only: not a plugin contract.</summary>
public interface ISingerLastSang
{
    /// <summary>Their last song, or null when they have never sung.</summary>
    /// <remarks>Throws when it cannot be read, so a failure is never mistaken for a first-timer.</remarks>
    Task<LastSang?> ReadAsync(Guid singerId);
}

/// <summary>Reads the night log first: it records when each song started and how long it played, so
/// it knows when the song ended. A turn records only when it was queued, which is all there is for
/// history from before the night log; the newer of the two wins, so a turn the log missed still counts.</summary>
public sealed class SingerLastSang(
    INightEventsRepository events,
    IPerformancesRepository performances,
    IMediaService media,
    INightLog? nightLog = null) : ISingerLastSang
{
    public async Task<LastSang?> ReadAsync(Guid singerId)
    {
        // A song that just ended may still be waiting in the night log's write queue.
        if (nightLog is not null)
            await nightLog.FlushAsync();

        var logged = await events.ReadLastSongBySingerAsync(singerId);
        var fromLog = logged is null
            ? null
            : new LastSang(logged.OccurredAt.AddSeconds(logged.PlayedSeconds ?? 0), logged.SongTitle, logged.SongArtist, logged.VenueId);

        var turn = (await performances.ReadBySingerIdAsync(singerId, 1, 1, PerformanceFilter.UnQueued)).Items.FirstOrDefault();
        if (turn is null || (fromLog is not null && turn.CreatedDate <= fromLog.EndedAtUtc))
            return fromLog;

        var song = await media.ReadAsync(turn.MediaId);
        return new LastSang(turn.CreatedDate, song?.Title, string.IsNullOrWhiteSpace(song?.Artist) ? null : song.Artist, turn.VenueId);
    }
}
