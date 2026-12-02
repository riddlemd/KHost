using KHost.Abstractions.Models.QueueRotation;

namespace KHost.Common.QueueRotation;

/// <summary>What a rotation mode asks of its context, read the same way by every mode, the host's
/// and a plugin's.</summary>
public static class QueueRotationContexts
{
    /// <summary>How many songs <paramref name="singerId"/> has sung tonight; 0 for a singer with none
    /// counted.</summary>
    public static int SongsSungTonightBy(this QueueRotationContext context, Guid singerId)
        => context.SongsSungTonight.TryGetValue(singerId, out var count) ? count : 0;

    /// <summary>Minutes since <paramref name="singer"/> last sang, as of
    /// <see cref="QueueRotationContext.Now"/>. A singer who never has counts from
    /// <see cref="DateTime.MinValue"/>, so waits longest of all.</summary>
    public static double MinutesWaitedBy(this QueueRotationContext context, RotationSinger singer)
        => (context.Now - (singer.LastSangOn ?? DateTime.MinValue)).TotalMinutes;

    /// <summary>The queue in its current order with the finished singer moved where
    /// <paramref name="mode"/> places them (see <see cref="DropPositionHelper.ApplyDropPosition"/>);
    /// unchanged when nobody finished, as on a join.</summary>
    public static IReadOnlyList<Guid> OrderWithFinishedSingerDropped(this QueueRotationContext context, DropPositionMode mode, int fixedIndex)
    {
        var queueIds = context.Queue.Select(singer => singer.Id).ToList();

        return context.FinishedSingerId is { } finishedId
            ? DropPositionHelper.ApplyDropPosition(queueIds, finishedId, mode, fixedIndex, Random.Shared)
            : queueIds;
    }
}
