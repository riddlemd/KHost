using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.ShortMode;

namespace KHost.UserInterface.Services;

/// <summary>The queued performances the dashboard's panels show, read once per change for the
/// console window: a singer click (one <see cref="SingerQueueChanged"/>) used to read the whole
/// queue three times, once each for the Singer Queue, the selected singer and the search results.</summary>
public interface IQueuedPerformances
{
    /// <summary>Every queued performance, as <see cref="IPerformanceService.ReadQueuedAsync"/> reads
    /// them. A new list each call; the performances in it are shared until the next change.</summary>
    Task<List<Performance>> ReadAsync();
}

/// <summary>Holds one read until any change a panel redraws the queue for, or a second at most, so
/// a panel opened later never shows an old read. Scoped: one per console window.</summary>
/// <remarks>Subscribes when it is made, which is when the first panel is made, so it hears each
/// change before any panel does (the broker calls handlers in the order they subscribed).</remarks>
public sealed class QueuedPerformances : IQueuedPerformances, IDisposable
{
    /// <summary>Panels asking for the same change ask within milliseconds; anything later reads again.</summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(1);

    private readonly IPerformanceService _performances;
    private readonly TimeProvider _time;
    private readonly List<IDisposable> _subscriptions;
    private readonly Lock _gate = new();

    private Task<List<Performance>>? _read;
    private DateTimeOffset _readAt;

    public QueuedPerformances(IPerformanceService performances, IMessageBroker broker, TimeProvider time)
    {
        _performances = performances;
        _time = time;
        _subscriptions =
        [
            broker.Subscribe<SingerQueueChanged>(_ => Forget()),
            broker.Subscribe<PerformancesChanged>(_ => Forget()),
            broker.Subscribe<ShortPlansChanged>(_ => Forget()),
            broker.Subscribe<MediaLibraryChanged>(_ => Forget()),
            broker.Subscribe<VenuesChanged>(_ => Forget()),
            broker.Subscribe<SelectedVenueChanged>(_ => Forget()),
        ];
    }

    public async Task<List<Performance>> ReadAsync()
    {
        Task<List<Performance>> read;
        lock (_gate)
        {
            if (_read is null || _read.IsFaulted || _read.IsCanceled || _time.GetUtcNow() - _readAt >= MaxAge)
            {
                _read = _performances.ReadQueuedAsync();
                _readAt = _time.GetUtcNow();
            }

            read = _read;
        }

        return [.. await read];
    }

    /// <summary>A change: the next panel to ask reads again. A read still on its way serves only
    /// those already waiting on it.</summary>
    private void Forget()
    {
        lock (_gate)
            _read = null;
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
    }
}
