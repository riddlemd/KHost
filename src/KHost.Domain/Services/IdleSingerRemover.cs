using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>Takes singers out of the queue once they have sat there with no songs for as long as the
/// venue allows (<see cref="KHost.Abstractions.Models.Venue.VenueSettings.RemoveIdleSingersAfterMinutes"/>).</summary>
/// <remarks>The wait starts the first time a singer is seen with nothing queued and is forgotten the
/// moment they have a song again, so it always counts from when they last ran out. A change to the
/// queue or the songs is looked at straight away, so the wait starts on time; a clock checks the rest.
/// The singer on the mic is never removed, even while their last song plays, nor the one the host
/// selected, whom the host may be working with, nor one the host pinned (<see cref="IPinnedSingers"/>).
/// The queue's own pick of its first singer after a song
/// is not the host choosing, so it spares nobody.</remarks>
public sealed class IdleSingerRemover : IStartsWithTheHost, IIdleSingerCountdown, IDisposable
{
    /// <summary>How often the waits are checked: removal lands within this of the venue's minutes.</summary>
    internal static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(10);

    private readonly ILogger<IdleSingerRemover> _logger;
    private readonly IVenuesService _venues;
    private readonly ISingerQueueService _queue;
    private readonly IHostSelectedSinger _hostSelection;
    private readonly IPerformanceService _performances;
    private readonly IPinnedSingers _pins;
    private readonly TimeProvider _time;
    private readonly ITimer _clock;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly SemaphoreSlim _sweeping = new(1, 1);
    private readonly Dictionary<Guid, DateTimeOffset> _emptySince = [];

    // Guards _emptySince and _limit: the sweep writes them, the console reads them on its own thread.
    private readonly Lock _gate = new();
    private TimeSpan _limit;
    private readonly IMessageBroker _broker;

    // Resolved on use: playback is built from the display providers, which reach the queue.
    private readonly IServiceProvider _services;
    private readonly INightLog? _nightLog;
    private IPlaybackService? Playback => _services.GetService<IPlaybackService>();

    public IdleSingerRemover(
        ILogger<IdleSingerRemover> logger,
        IMessageBroker broker,
        IVenuesService venues,
        ISingerQueueService queue,
        IHostSelectedSinger hostSelection,
        IPerformanceService performances,
        IPinnedSingers pins,
        IServiceProvider services,
        TimeProvider time,
        INightLog? nightLog = null)
    {
        _nightLog = nightLog;
        _broker = broker;
        _logger = logger;
        _venues = venues;
        _queue = queue;
        _hostSelection = hostSelection;
        _performances = performances;
        _pins = pins;
        _services = services;
        _time = time;

        _subscriptions.Add(broker.Subscribe<SingerQueueChanged>(_ => Sweep()));
        _subscriptions.Add(broker.Subscribe<PerformancesChanged>(_ => Sweep()));
        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => Sweep()));
        _clock = time.CreateTimer(_ => Sweep(), null, CheckEvery, CheckEvery);
    }

    private void Sweep() => _ = SweepSafelyAsync();

    private async Task SweepSafelyAsync()
    {
        try
        {
            await SweepAsync();
        }
        catch (Exception ex)
        {
            // A failed check is retried on the next tick; it must never take the host down.
            _logger.LogWarning(ex, "Checking for singers with no songs failed");
        }
    }

    /// <summary>One look at the queue: starts the wait for anyone newly without songs, forgets anyone
    /// who has one again, and removes those whose wait is up.</summary>
    internal async Task SweepAsync()
    {
        await _sweeping.WaitAsync();
        HashSet<Guid> countingBefore;
        lock (_gate) countingBefore = [.. _emptySince.Keys];
        try
        {
            await SweepOnceAsync();
        }
        finally
        {
            _sweeping.Release();
        }

        // Said once someone starts or stops counting, so the console shows or drops their hourglass at
        // once; the minutes passing are the reader's own clock.
        bool moved;
        lock (_gate) moved = !countingBefore.SetEquals(_emptySince.Keys);
        if (moved)
            _broker.Announce(new IdleCountdownsChanged());
    }

    private async Task SweepOnceAsync()
    {
        var minutes = (await _venues.ReadSelectedVenueAsync())?.Settings?.RemoveIdleSingersAfterMinutes ?? 0;
        var waiting = _queue.Users;
        if (minutes <= 0 || waiting.Count == 0)
        {
            lock (_gate)
            {
                _emptySince.Clear();
                _limit = TimeSpan.Zero;
            }
            return;
        }

        var withSongs = (await _performances.ReadQueuedAsync()).Select(p => p.SingerId).ToHashSet();
        var onTheMic = Playback?.CurrentPerformance?.SingerId;

        // The host may be picking their song right now. Treated like having one, so the wait
        // starts from zero once the host moves on.
        var selected = _hostSelection.HostSelectedUserId;
        var limit = TimeSpan.FromMinutes(minutes);
        lock (_gate) _limit = limit;
        var now = _time.GetUtcNow();
        var idle = new HashSet<Guid>();

        foreach (var singer in waiting)
        {
            // Pinned by the host: kept however long they go without a song, and like the selected
            // singer their wait starts from zero once unpinned.
            if (withSongs.Contains(singer.Id) || singer.Id == onTheMic || singer.Id == selected || _pins.IsPinned(singer.Id))
                continue;

            idle.Add(singer.Id);
            DateTimeOffset since;
            lock (_gate)
            {
                if (!_emptySince.TryGetValue(singer.Id, out since))
                {
                    _emptySince[singer.Id] = now;
                    continue;
                }
            }

            if (now - since < limit)
                continue;

            _logger.LogInformation("Removing {Singer} from the queue: no songs for {Minutes} minutes", singer.Name, minutes);
            lock (_gate) _emptySince.Remove(singer.Id);
            idle.Remove(singer.Id);
            using (_nightLog?.Scope(NightEventKind.SingerRemovedIdle))
                await _queue.RemoveUserAsync(singer.Id);
        }

        // Anyone who left the queue, or has a song again, starts from zero next time.
        lock (_gate)
        {
            foreach (var id in _emptySince.Keys.Where(id => !idle.Contains(id)).ToList())
                _emptySince.Remove(id);
        }
    }

    public TimeSpan? TimeLeft(Guid singerId)
    {
        lock (_gate)
        {
            if (_limit <= TimeSpan.Zero || !_emptySince.TryGetValue(singerId, out var since))
                return null;

            var left = since + _limit - _time.GetUtcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public void Dispose()
    {
        _clock.Dispose();
        _subscriptions.Dispose();
    }
}
