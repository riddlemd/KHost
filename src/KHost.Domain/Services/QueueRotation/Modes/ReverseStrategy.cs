using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services.QueueRotation;
using KHost.Common.QueueRotation;

namespace KHost.Domain.Services.QueueRotation.Modes;

public class ReverseStrategy : IQueueRotationMode
{
    public string Id => "reverse";
    public string Name => "Reverse / LIFO";
    public string Description => "Newest singer performs next: the queue runs in reverse join order.";

    public Task<IReadOnlyList<Guid>> ApplyAsync(QueueRotationContext context)
    {
        if (context.JoiningSingerId is { } joinerId && context.FinishedSingerId is null)
        {
            var queueIds = context.Queue.Select(u => u.Id).ToList();
            queueIds.Remove(joinerId);
            queueIds.Insert(0, joinerId);
            return Task.FromResult<IReadOnlyList<Guid>>(queueIds);
        }

        return Task.FromResult(context.OrderWithFinishedSingerDropped(DropPositionMode.End, fixedIndex: 0));
    }
}
