using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services.QueueRotation;
using KHost.Common.QueueRotation;

namespace KHost.Domain.Services.QueueRotation.Modes;

public class FifoStrategy : IQueueRotationMode
{
    public string Id => "fifo";
    public string Name => "FIFO (classic)";
    public string Description => "Singers rotate in the order they joined. The finished singer drops back to a configurable position.";

    // A join leaves the order as it is; the joiner was appended at the end.
    public Task<IReadOnlyList<Guid>> ApplyAsync(QueueRotationContext context)
        => Task.FromResult(context.OrderWithFinishedSingerDropped(context.Config.DropPosition, context.Config.DropFixedIndex));
}
