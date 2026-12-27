using KHost.DataAccess.Models;

namespace KHost.DataAccess.Repositories;

/// <summary>The night log's rows. Host-only: no plugin reaches it.</summary>
public interface INightEventsRepository
{
    /// <summary>Writes one event.</summary>
    Task AddAsync(NightEvent nightEvent);

    /// <summary>Every event from <paramref name="fromUtc"/> (inclusive) to <paramref name="toUtc"/>
    /// (exclusive), oldest first.</summary>
    Task<IReadOnlyList<NightEvent>> ReadBetweenAsync(DateTime fromUtc, DateTime toUtc);

    /// <summary>The singer's newest song: sung through, or stopped once it had started. Null when
    /// the night log has none of theirs.</summary>
    Task<NightEvent?> ReadLastSongBySingerAsync(Guid singerId);
}
