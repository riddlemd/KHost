using KHost.Abstractions.Models;

namespace KHost.Abstractions.Services;

/// <summary>The rotation: which singers are in tonight, in what order, and who the console has
/// selected.</summary>
/// <remarks>Each singer's own songs are <see cref="IPerformanceService"/>'s; this orders the singers.
/// A plugin TAKES it — typically to read <see cref="SelectedUserId"/> before enqueuing through
/// <see cref="IPerformanceService.CreateAndEnqueueAsync"/>. The order and selection survive a
/// restart. A singer deleted from the library leaves the queue on their own, with the songs they had
/// waiting.
///
/// <para>A host singleton, callable from any thread; changes never interleave. Every change announces
/// <see cref="KHost.Abstractions.Messaging.Messages.SingerQueueChanged"/>.</para></remarks>
public interface ISingerQueueService
{

    /// <summary>The singers in queue order; the first is up next, or singing.</summary>
    IReadOnlyList<KHostUser> Users { get; }

    /// <summary>The singer the console is acting for — whose songs a pick is queued under — or null.
    /// </summary>
    Guid? SelectedUserId { get; }

    /// <summary>The user behind <see cref="SelectedUserId"/>, or null.</summary>
    KHostUser? SelectedUser { get; }

    /// <summary>True while the first singer is at the microphone, so nobody can be moved above
    /// them nor they moved down.</summary>
    bool IsTopSlotLocked { get; }

    /// <summary>Restores the saved order and selection. Called once by the host at startup.</summary>
    Task InitializeAsync();

    /// <summary>Selects a singer, or no one with null.</summary>
    Task SelectUserAsync(Guid? userId);

    /// <summary>Adds a singer, placed by the venue's rotation rules. Selection is untouched — a
    /// remote sign-up must not steal the console's current selection mid-show.</summary>
    Task AddUserAsync(Guid userId);

    /// <summary>Adds a singer, placed by the venue's rotation rules, and selects them — one change,
    /// saved and announced once. For the console's own add form, where the host who just typed the
    /// name expects that singer open next.</summary>
    Task AddAndSelectUserAsync(Guid userId);

    /// <summary>Takes a singer out of the queue. Their queued songs stay queued.</summary>
    Task RemoveUserAsync(Guid userId);

    /// <summary>Moves a singer one place earlier and selects them; never above a locked top slot.
    /// </summary>
    Task MoveUserUpAsync(Guid userId);

    /// <summary>Moves a singer one place later and selects them; never out of a locked top slot.
    /// </summary>
    Task MoveUserDownAsync(Guid userId);

    /// <summary>Moves a singer to the front. Does nothing while the top slot is locked.</summary>
    Task MoveUserToStartAsync(Guid userId);

    /// <summary>Moves a singer to <paramref name="newIndex"/>, 0-based and clamped to the queue.</summary>
    /// <remarks>Refused for index 0 while the top slot is locked.</remarks>
    Task MoveUserToIndexAsync(Guid userId, int newIndex);

    /// <summary>Reorders the queue after a performance per the rotation config (fifo default).</summary>
    /// <remarks>Then selects whoever is first. A rotation rule that fails leaves the order as it was
    /// rather than breaking the queue.</remarks>
    Task RotateQueueAsync(Guid finishedSingerId);

    /// <summary>Re-reads every singer's details and announces, for after a singer was edited.</summary>
    Task RefreshAsync();

    /// <summary>What Close does when the host closes KHost: empties the queue and deletes the songs
    /// still waiting to be sung. Songs already sung, and the singers themselves, are kept.</summary>
    /// <remarks>Announces nothing. Restarting KHost keeps the queue and does not call this.</remarks>
    Task ClearAsync();

    /// <summary>Pins the first singer in place while they sing. Playback calls it on load.</summary>
    /// <remarks>Announces nothing.</remarks>
    void LockTopSlot();

    /// <summary>Releases <see cref="LockTopSlot"/>. Playback calls it when the song ends.</summary>
    void UnlockTopSlot();
}
