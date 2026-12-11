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

    /// <summary>Moves a queued song to <paramref name="to"/>, who need not be in tonight's queue: a
    /// typed name that matches nobody becomes a new singer, and a singer not in the queue joins its
    /// end and is selected, once the song is theirs. The same rules hold as
    /// <see cref="MoveToSingerAsync(Guid, Guid)"/>, and a refusal changes nothing: no singer is left
    /// created or added.</summary>
    /// <returns>As <see cref="MoveToSingerAsync(Guid, Guid)"/>; a <see cref="EnqueueResultType.Queued"/>
    /// result's song names the singer it went to.</returns>
    /// <exception cref="KHost.Abstractions.Exceptions.KHostException">A new name taken between the lookup and
    /// the create (KH-USER-NAME-TAKEN); nothing has moved.</exception>
    Task<EnqueueResult?> MoveToSingerAsync(Guid performanceId, SongMoveTarget to);
}

/// <summary>Who a queued song goes to: a known singer by id, or a name typed for a new one.</summary>
/// <param name="SingerId">The singer picked, or null for a typed name (looked up first, so a name
/// that is already a singer's goes to them).</param>
/// <param name="Name">What the host picked or typed.</param>
public sealed record SongMoveTarget(Guid? SingerId, string Name)
{
    public static SongMoveTarget Known(KHostUser singer) => new(singer.Id, singer.Name);

    public static SongMoveTarget Typed(string name) => new(null, name.Trim());
}
