using System.Collections.Immutable;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UserInterface.Services;

/// <summary>The selected venue as it is in effect, read once per <see cref="SelectedVenueChanged"/>
/// for the whole console window and handed to every panel that shows part of it.</summary>
/// <remarks>Scoped, so one per circuit. The announcement comes for a venue or host picked, a save of
/// either's settings and the sign-ups lock, and every dashboard shortcut's save leads to one, so a
/// read per panel cost about ten identical reads each time. The reading handed out is shared: a
/// listener only shows it, and a save reads its own (<see cref="TonightsSetting"/>).</remarks>
public sealed class SelectedVenueChanges : IDisposable
{
    private readonly IVenuesService _venues;
    private readonly ILogger<SelectedVenueChanges> _logger;
    private readonly IDisposable _subscription;

    private ImmutableList<Action<Venue?>> _listeners = [];
    private int _generation;

    public SelectedVenueChanges(IVenuesService venues, IMessageBroker broker, ILogger<SelectedVenueChanges> logger)
    {
        _venues = venues;
        _logger = logger;

        // Started rather than awaited: broker handlers run one at a time, and the read must not
        // hold up the rest of the host's.
        _subscription = broker.Subscribe<SelectedVenueChanged>(_ => LastRefresh = RefreshAsync());
    }

    /// <summary>The read the last announcement started, for a test to await.</summary>
    internal Task LastRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>Calls <paramref name="listener"/> with each new reading (null with no venue selected),
    /// on whatever thread the read finished on, until the returned handle is disposed.</summary>
    public IDisposable Subscribe(Action<Venue?> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);

        ImmutableInterlocked.Update(ref _listeners, list => list.Add(listener));
        return new Subscription(() => ImmutableInterlocked.Update(ref _listeners, list => list.Remove(listener)));
    }

    private async Task RefreshAsync()
    {
        var generation = Interlocked.Increment(ref _generation);

        Venue? venue;
        try
        {
            venue = await _venues.ReadSelectedVenueAsync();
        }
        catch (Exception ex)
        {
            // Never thrown on: nothing awaits this, and the panels keep what they show now.
            _logger.LogWarning(ex, "The selected venue could not be read after it changed; the console keeps showing its last reading");
            return;
        }

        // A newer change is reading already; an older reading arriving last must not win.
        if (generation != Volatile.Read(ref _generation)) return;

        foreach (var listener in _listeners)
        {
            try
            {
                listener(venue);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A panel failed to take the selected venue's new settings");
            }
        }
    }

    public void Dispose() => _subscription.Dispose();

    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;

        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}
