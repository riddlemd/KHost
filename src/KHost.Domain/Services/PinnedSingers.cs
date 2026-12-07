using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;

namespace KHost.Domain.Services;

/// <summary>Which pins changed; the queue redraws. Host-only: not a plugin message.</summary>
public sealed record SingerPinsChanged;

/// <summary>Singers the host pinned to the queue: idle removal (<see cref="IdleSingerRemover"/>)
/// skips them however long they go without a song.</summary>
/// <remarks>A pin lasts until the host unpins the singer or the singer leaves the queue, whether
/// removed by hand or cleared as the show closes. Held in memory only, so closing KHost takes every
/// pin with it. Host-only: not a plugin contract.</remarks>
public interface IPinnedSingers
{
    bool IsPinned(Guid singerId);

    /// <summary>Pins an unpinned singer, unpins a pinned one.</summary>
    void Toggle(Guid singerId);
}

public sealed class PinnedSingers : IPinnedSingers, IStartsWithTheHost, IDisposable
{
    private readonly IMessageBroker _broker;
    private readonly ISingerQueueService _queue;
    private readonly IDisposable _subscription;
    private readonly Lock _gate = new();
    private readonly HashSet<Guid> _pinned = [];

    public PinnedSingers(IMessageBroker broker, ISingerQueueService queue)
    {
        _broker = broker;
        _queue = queue;
        _subscription = broker.Subscribe<SingerQueueChanged>(_ => ForgetThoseWhoLeft());
    }

    public bool IsPinned(Guid singerId)
    {
        lock (_gate) return _pinned.Contains(singerId);
    }

    public void Toggle(Guid singerId)
    {
        lock (_gate)
        {
            if (!_pinned.Remove(singerId))
                _pinned.Add(singerId);
        }

        _broker.Announce(new SingerPinsChanged());
    }

    // Removed by hand or cleared as the show closes: back later as a new arrival, unpinned.
    private void ForgetThoseWhoLeft()
    {
        var waiting = _queue.Users.Select(user => user.Id).ToHashSet();

        int removed;
        lock (_gate) removed = _pinned.RemoveWhere(id => !waiting.Contains(id));

        if (removed > 0)
            _broker.Announce(new SingerPinsChanged());
    }

    public void Dispose() => _subscription.Dispose();
}
