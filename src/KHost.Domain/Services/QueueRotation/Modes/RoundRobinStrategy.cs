using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services.QueueRotation;
using KHost.Common.QueueRotation;

namespace KHost.Domain.Services.QueueRotation.Modes;

public class RoundRobinStrategy : IQueueRotationMode
{
    public string Id => "round-robin";
    public string Name => "Round robin (fixed order)";
    public string Description => "Each singer gets exactly one slot per round. No one goes twice until everyone has gone once.";

    // A join leaves the order as it is; the joiner was appended at the end, so last in this round.
    public Task<IReadOnlyList<Guid>> ApplyAsync(QueueRotationContext context)
        => Task.FromResult(context.OrderWithFinishedSingerDropped(DropPositionMode.End, fixedIndex: 0));
}
