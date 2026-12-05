using KHost.Abstractions.Models;

namespace KHost.Domain.Services;

/// <summary>Hands a queued song to another singer: the host's "Move to singer…".</summary>
/// <remarks>Kept off <see cref="KHost.Abstractions.Services.IPerformanceService"/>, which plugins
/// call, so adding it is no contracts change.</remarks>
public interface IQueuedSongMover
{
    /// <summary>Moves a queued song to the end of <paramref name="singerId"/>'s list, sung under their
    /// own name, holding it to the venue's duplicate rules as adding it would be (the song itself never
    /// counts against itself).</summary>
    /// <returns>Null when there is nothing to move: not queued, on screen now, or already theirs.
    /// Otherwise <see cref="EnqueueResultType.Queued"/>, or the rule that refused it
    /// (<see cref="EnqueueResultType.AlreadyQueued"/>, <see cref="EnqueueResultType.QueuedForAnotherSinger"/>,
    /// <see cref="EnqueueResultType.DeclinedAtWarning"/>), with the song left where it was.</returns>
    Task<EnqueueResult?> MoveToSingerAsync(Guid performanceId, Guid singerId);
}
