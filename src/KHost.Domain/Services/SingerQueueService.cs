using KHost.Abstractions.Models;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.QueueRotation;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

public class SingerQueueService : ISingerQueueService, IHostSelectedSinger, IDisposable
{
    private const string _cacheKey = "singer-queue";

    private readonly ILogger<SingerQueueService> _logger;
    private readonly ICacheService _cacheService;
    private readonly IPerformanceService _performanceService;
    private readonly IUsersRepository _usersRepository;
    private readonly IPerformancesRepository _performancesRepository;
    private readonly IVenuesService _venuesService;
    private readonly IAnalyticsService _analytics;
    private readonly IQueueRotationStrategyFactory _rotationStrategyFactory;
    private readonly IShowNightClock _showNight;
    private readonly IMessageBroker _broker;
    private readonly INightLog? _nightLog;
    private readonly List<Guid> _userIds = [];
    // A singleton with no other synchronization: ReconcileSingersAsync runs on its own
    // Task.Run off a broker subscription and would otherwise mutate _userIds while a UI call
    // is enumerating it.
    private readonly SemaphoreSlim _lock = new(1, 1);
    private List<KHostUser> _cachedUsers = [];
    private readonly SubscriptionSet _subscriptions = new();

    /// <summary>How long disposal waits out a prune still writing the queue.</summary>
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(5);

    // Set under _lock, so a prune queued before disposal and started after it writes nothing.
    private bool _disposed;

    // False only for the queue's own pick after a song. A selection restored at start counts as the
    // host's: who made it is not saved, and sparing a singer one song too long is the safe mistake.
    private bool _selectedByHost = true;

    public IReadOnlyList<KHostUser> Users => _cachedUsers.AsReadOnly();
    public Guid? SelectedUserId { get; private set; }
    public KHostUser? SelectedUser =>
        SelectedUserId is { } id ? _cachedUsers.FirstOrDefault(u => u.Id == id) : null;
    public Guid? HostSelectedUserId => _selectedByHost ? SelectedUserId : null;
    public bool IsTopSlotLocked { get; private set; }

    /// <summary>The reconcile the last <see cref="UsersChanged"/> started; it runs detached from the announcement.</summary>
    internal Task Reconciling { get; private set; } = Task.CompletedTask;

    public SingerQueueService(
        ILogger<SingerQueueService> logger,
        ICacheService cacheService,
        IPerformanceService performanceService,
        IUsersRepository usersRepository,
        IPerformancesRepository performancesRepository,
        IVenuesService venuesService,
        IAnalyticsService analytics,
        IQueueRotationStrategyFactory rotationStrategyFactory,
        IShowNightClock showNight,
        IMessageBroker broker,
        INightLog? nightLog = null)
    {
        _nightLog = nightLog;
        _logger = logger;
        _cacheService = cacheService;
        _performanceService = performanceService;
        _usersRepository = usersRepository;
        _performancesRepository = performancesRepository;
        _venuesService = venuesService;
        _analytics = analytics;
        _rotationStrategyFactory = rotationStrategyFactory;
        _showNight = showNight;
        _broker = broker;

        // The queue holds ids only and caches what they resolve to, so deletes and edits (a foreign
        // key included) reach it off this announcement rather than via whoever changed the user.
        _subscriptions.Add(broker.Subscribe<UsersChanged>(message => { Reconciling = Task.Run(ReconcileSingersAsync); }));
    }

    /// <summary>Drops singers who no longer exist, and the songs they had waiting, and re-reads the
    /// rest so <see cref="Users"/> carries their current details.</summary>
    /// <remarks>Queued songs are deleted, not unqueued; nobody sang them yet. Announces only when a
    /// singer left or a cached one changed, since every user edit anywhere lands here.</remarks>
    private async Task ReconcileSingersAsync()
    {
        try
        {
            await _lock.WaitAsync();
            try
            {
                if (_disposed) return;

                var resolved = await _usersRepository.ReadManyAsync(_userIds.ToList());
                var found = resolved.Select(u => u.Id).ToHashSet();
                var missing = _userIds.Where(id => !found.Contains(id)).ToList();

                if (missing.Count == 0)
                {
                    if (SameDetails(_cachedUsers, resolved))
                        return;

                    _cachedUsers = resolved;
                }
                else
                {
                    foreach (var id in missing)
                    {
                        _userIds.Remove(id);

                        if (SelectedUserId == id)
                            SelectedUserId = null;

                        var queued = await _performanceService.ReadBySingerIdAsync(id, pageSize: 0, filter: PerformanceFilter.Queued);

                        foreach (var performance in queued.Items)
                            await _performanceService.DeleteAsync(performance.Id);

                        _logger.LogInformation(
                            "Took deleted singer {UserId} out of the queue with {Count} song(s) waiting",
                            id, queued.Items.Count);
                    }

                    await NotifyLockedAsync();
                }
            }
            finally
            {
                _lock.Release();
            }

            PublishChanged();
        }
        catch (Exception ex)
        {
            // A queue that fails to tidy itself must not take the announcement down with it; the
            // next user change tries again.
            _logger.LogWarning(ex, "Could not reconcile the queue's singers with the users they name");
        }
    }

    // Covers what a queue row draws from a singer; a field left out here goes stale on screen
    // until the queue itself next moves.
    private static bool SameDetails(IReadOnlyList<KHostUser> cached, IReadOnlyList<KHostUser> fresh)
    {
        if (cached.Count != fresh.Count) return false;

        for (var i = 0; i < cached.Count; i++)
        {
            var (a, b) = (cached[i], fresh[i]);

            if (a.Id != b.Id || a.Name != b.Name || a.Notes != b.Notes)
                return false;

            if (!a.Groups.Select(g => g.Id).ToHashSet().SetEquals(b.Groups.Select(g => g.Id)))
                return false;

            if (!a.ForeignKeys.Select(k => (k.Source, k.Key, k.IsEphemeral)).ToHashSet()
                    .SetEquals(b.ForeignKeys.Select(k => (k.Source, k.Key, k.IsEphemeral))))
                return false;
        }

        return true;
    }

    /// <remarks>Waits out a prune mid-save: it runs detached off the broker, and a save landing
    /// after the owner has moved on (a shutdown, a test deleting its cache) races that teardown.
    /// </remarks>
    public void Dispose()
    {
        _subscriptions.Dispose();

        if (!_lock.Wait(DisposeWait)) return;

        _disposed = true;
        _lock.Release();
    }

    public async Task SelectUserAsync(Guid? userId)
    {
        // A reselect of who's already selected changes nothing; skipping it is what lets a caller's
        // redundant SelectUserAsync right after AddUserAsync land as a no-op instead of a second announce.
        // The host clicking the singer the queue picked after a song still makes the pick theirs.
        if (userId == SelectedUserId)
        {
            _selectedByHost = true;
            return;
        }

        await _lock.WaitAsync();
        try
        {
            await SelectUserLockedAsync(userId, byHost: true);
        }
        finally
        {
            _lock.Release();
        }

        PublishChanged();
    }

    public async Task AddUserAsync(Guid userId)
    {
        await _lock.WaitAsync();
        try
        {
            if (!await AddUserLockedAsync(userId))
                return;

            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        PublishChanged();
    }

    // A plugin offering remote sign-up calls plain AddUserAsync mid-show; selecting the joiner
    // there would steal the host's current selection out from under them. This is for the console's
    // own add form, where the host just typed the name and expects that singer open next.
    public async Task AddAndSelectUserAsync(Guid userId)
    {
        await _lock.WaitAsync();
        try
        {
            await AddUserLockedAsync(userId);
            await SelectUserLockedAsync(userId, byHost: true);
        }
        finally
        {
            _lock.Release();
        }

        PublishChanged();
    }

    public async Task RotateQueueAsync(Guid finishedSingerId)
    {
        bool hadSingers;

        await _lock.WaitAsync();
        try
        {
            hadSingers = _userIds.Count > 0;

            if (hadSingers)
            {
                var config = await ReadRotationConfigAsync();

                await ApplyRotationAsync(config, finishedSingerId: finishedSingerId, joiningSingerId: null);
                await SelectFirstUserInQueueLockedAsync();
            }
        }
        finally
        {
            _lock.Release();
        }

        if (hadSingers)
            PublishChanged();
    }

    public async Task RemoveUserAsync(Guid userId)
    {
        await _lock.WaitAsync();
        try
        {
            if (_userIds.Remove(userId))
                _nightLog?.Record(new NightEvent { Kind = NightEventKind.SingerLeft, SingerId = userId });

            if (SelectedUserId == userId)
                SelectedUserId = null;

            _logger.LogInformation("User {UserId} removed from queue", userId);

            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        PublishChanged();
    }

    public async Task MoveUserUpAsync(Guid userId)
    {
        var places = 0;

        await _lock.WaitAsync();
        try
        {
            var idx = _userIds.IndexOf(userId);

            SelectedUserId = userId;
            _selectedByHost = true;

            if (idx > 0 && !(idx == 1 && IsTopSlotLocked))
            {
                (_userIds[idx], _userIds[idx - 1]) = (_userIds[idx - 1], _userIds[idx]);
                places = 1;

                _logger.LogDebug("User {UserId} moved up from position {OldIndex} to {NewIndex}", userId, idx, idx - 1);
            }

            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        await AnnounceMovedUpAsync(userId, places);
        PublishChanged();
    }

    public async Task MoveUserDownAsync(Guid userId)
    {
        await _lock.WaitAsync();
        try
        {
            var idx = _userIds.IndexOf(userId);

            SelectedUserId = userId;
            _selectedByHost = true;

            // Mirrors MoveUserUpAsync's guard: index 0 is the locked slot here, so leaving it
            // downward is exactly as forbidden as another singer displacing it from above.
            if (idx >= 0 && idx < _userIds.Count - 1 && !(idx == 0 && IsTopSlotLocked))
            {
                (_userIds[idx], _userIds[idx + 1]) = (_userIds[idx + 1], _userIds[idx]);
                _nightLog?.Record(new NightEvent { Kind = NightEventKind.SingerMovedDown, SingerId = userId, Places = 1 });

                _logger.LogDebug("User {UserId} moved down from position {OldIndex} to {NewIndex}", userId, idx, idx + 1);
            }

            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        PublishChanged();
    }

    public async Task MoveUserToStartAsync(Guid userId)
    {
        var places = 0;

        await _lock.WaitAsync();
        try
        {
            var idx = _userIds.IndexOf(userId);

            if (idx <= 0 || IsTopSlotLocked) return;

            _userIds.RemoveAt(idx);

            _userIds.Insert(0, userId);
            places = idx;

            _logger.LogDebug("User {UserId} moved to start of queue", userId);

            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        await AnnounceMovedUpAsync(userId, places);
        PublishChanged();
    }

    /// <summary>Only the host's own moves up: the "moved up for a tip" mark pairs them with tips.</summary>
    private Task AnnounceMovedUpAsync(Guid userId, int places)
        => places > 0 ? _broker.PublishAsync(new SingerMovedUpByHost(userId, places)) : Task.CompletedTask;

    public void LockTopSlot() => IsTopSlotLocked = true;

    public void UnlockTopSlot() => IsTopSlotLocked = false;

    public async Task MoveUserToIndexAsync(Guid userId, int newIndex)
    {
        var places = 0;

        await _lock.WaitAsync();
        try
        {
            var idx = _userIds.IndexOf(userId);

            if (idx < 0) return;

            var clampedIndex = Math.Clamp(newIndex, 0, _userIds.Count - 1);

            // Checked after the clamp, so a negative index can't land on the locked slot, and the
            // singer at the mic can't be moved off it, as MoveUserDownAsync already refuses.
            if (IsTopSlotLocked && (idx == 0 || clampedIndex == 0)) return;

            _userIds.RemoveAt(idx);

            _userIds.Insert(clampedIndex, userId);
            places = idx - clampedIndex;

            if (places < 0)
                _nightLog?.Record(new NightEvent { Kind = NightEventKind.SingerMovedDown, SingerId = userId, Places = -places });

            _logger.LogDebug("User {UserId} moved to index {NewIndex}", userId, clampedIndex);

            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        await AnnounceMovedUpAsync(userId, places);
        PublishChanged();
    }

    public async Task RefreshAsync()
    {
        await _lock.WaitAsync();
        try
        {
            await NotifyLockedAsync();
        }
        finally
        {
            _lock.Release();
        }

        PublishChanged();
    }

    public async Task ClearAsync()
    {
        var venue = await _venuesService.ReadSelectedVenueAsync();

        // Said either way: a kept queue and a shutdown that never got here otherwise read the same.
        if (venue is null)
        {
            _logger.LogInformation("Singer queue kept on close: no venue is selected");
            return;
        }

        var settings = venue.Settings;

        if (settings.ClearQueueOnClose)
        {
            await _lock.WaitAsync();
            try
            {
                _userIds.Clear();

                SelectedUserId = null;

                await SaveAsync();
            }
            finally
            {
                _lock.Release();
            }

            _logger.LogInformation("Singer queue cleared on close");
            _nightLog?.Record(new NightEvent { Kind = NightEventKind.QueueCleared, Note = "KHost closing" });
        }
        else
        {
            _logger.LogInformation("Singer queue kept on close: venue {VenueName} keeps its queue", venue.Name);
        }

        // Null on a venue saved before the two were split, when the queue setting decided both.
        if (settings.ClearQueuedSongsOnClose ?? settings.ClearQueueOnClose)
        {
            await _performanceService.DeleteAllQueuedAsync();
            _logger.LogInformation("Queued songs cleared on close");
        }
        else
        {
            _logger.LogInformation("Queued songs kept on close: venue {VenueName} keeps them", venue.Name);
        }

        // After the songs: a singer whose only songs were just cleared never sang. A singer the
        // kept queue still lists is spared, or the queue would hold an id that resolves to nobody.
        if (settings.RemoveUnsungSingersOnClose)
        {
            List<Guid> queued;

            await _lock.WaitAsync();
            try
            {
                queued = [.. _userIds];
            }
            finally
            {
                _lock.Release();
            }

            var removed = await _usersRepository.DeleteUnsungAsync(queued);
            _logger.LogInformation("Removed {Count} singer(s) who never sang", removed);
        }
    }

    public async Task InitializeAsync()
    {
        var queueData = await _cacheService.LoadAsync<QueueCacheData>(_cacheKey);

        if (queueData is null || queueData.UserIds.Count == 0)
        {
            _logger.LogWarning("Singer queue cache was empty or missing");
            return;
        }

        await _lock.WaitAsync();
        try
        {
            _userIds.AddRange(queueData.UserIds);
            SelectedUserId = queueData.SelectedUserId;
            await ResolveAsync();
        }
        finally
        {
            _lock.Release();
        }

        _logger.LogInformation("Singer queue loaded ({Count} users)", queueData.UserIds.Count);
        PublishChanged();
    }

    // Venues saved before rotation existed read the JSON key back as null; default to fifo,
    // whose drop-to-end matches the classic rotation those venues already had.
    private async Task<QueueRotationConfig> ReadRotationConfigAsync()
        => (await _venuesService.ReadSelectedVenueAsync())?.Settings.QueueRotation ?? new QueueRotationConfig();

    private async Task ApplyRotationAsync(QueueRotationConfig config, Guid? finishedSingerId, Guid? joiningSingerId)
    {
        try
        {
            // The show night, not a calendar day, so the count does not reset while the room is
            // still singing. Read once: the count and the first-time boost must agree on it.
            var tonight = _showNight.TonightStartedAtUtc();

            var context = new QueueRotationContext
            {
                Queue = await BuildRotationSnapshotsAsync(config),
                FinishedSingerId = finishedSingerId,
                JoiningSingerId = joiningSingerId,
                Config = config,
                SongsSungTonight = await _performanceService.CountSungSinceAsync(_userIds, tonight),
                Now = DateTime.UtcNow,
                TonightStartedAt = tonight,
            };

            var newOrder = await _rotationStrategyFactory.Resolve(config).ApplyAsync(context);

            ApplyOrder(newOrder, finishedSingerId);

            _logger.LogInformation("Queue rotated with strategy '{StrategyId}'", config.StrategyId);
        }
        catch (Exception ex)
        {
            // Modes can come from plugins; a throwing strategy must not break the queue.
            _logger.LogWarning(ex, "Queue rotation failed; order left unchanged");
        }
    }

    private async Task<List<RotationSinger>> BuildRotationSnapshotsAsync(QueueRotationConfig config)
    {
        // Batched: rotation runs on every add and every song end, and a read per singer made each a
        // round trip per person in the room.
        var ids = _userIds.ToList();
        var lastSung = await _performancesRepository.ReadLastSungBySingersAsync(ids);

        var groupsBySinger = config.VipGroupId.HasValue
            ? (await _usersRepository.ReadManyAsync(ids)).ToDictionary(u => u.Id, u => (IReadOnlyList<Guid>)[.. u.Groups.Select(g => g.Id)])
            : [];

        return [.. ids.Select(id => new RotationSinger
        {
            Id = id,
            LastSangOn = lastSung.TryGetValue(id, out var sungOn) ? sungOn : null,
            GroupIds = groupsBySinger.GetValueOrDefault(id, []),
        })];
    }

    // A strategy may drop only the finished singer (their turn ends); anyone else missing is a
    // strategy bug from a plugin mode and is re-appended; duplicates and unknown ids are stripped.
    // While the top slot is locked its singer is at the mic and stays first, whatever the mode
    // made of a join (Reverse, the lotteries and the boosts all may put someone else there).
    private void ApplyOrder(IReadOnlyList<Guid> newOrder, Guid? finishedSingerId)
    {
        var current = new HashSet<Guid>(_userIds);
        var sanitized = newOrder.Where(current.Contains).Distinct().ToList();

        sanitized.AddRange(_userIds.Where(id => !sanitized.Contains(id) && id != finishedSingerId));

        if (IsTopSlotLocked && _userIds.Count > 0 && _userIds[0] is var performer
            && performer != finishedSingerId && sanitized.Remove(performer))
            sanitized.Insert(0, performer);

        if (finishedSingerId is { } finishedId && !sanitized.Contains(finishedId))
        {
            if (SelectedUserId == finishedId)
                SelectedUserId = null;

            _logger.LogInformation("Singer {UserId} left the queue after performing", finishedId);
        }

        _userIds.Clear();
        _userIds.AddRange(sanitized);
    }

    private async Task SaveAsync()
    {
        var queueData = new QueueCacheData
        {
            SelectedUserId = SelectedUserId,
            UserIds = _userIds
        };

        await _cacheService.SaveAsync(_cacheKey, queueData);
    }

    private async Task ResolveAsync()
    {
        _cachedUsers = await _usersRepository.ReadManyAsync(_userIds.ToList());
    }

    // Assumes _lock is held: resolves and saves, but never publishes, so a caller can release
    // the lock before the broker fans out to subscribers.
    private async Task NotifyLockedAsync()
    {
        _analytics.RecordQueueMutation();
        await ResolveAsync();
        await SaveAsync();
    }

    // Assumes _lock is held, shared by AddUserAsync and AddAndSelectUserAsync so the two differ only
    // in whether a select follows. False for a singer already queued: re-adding one (the host typing
    // their name again, a guest signing up twice) must not rotate them as a newcomer.
    private async Task<bool> AddUserLockedAsync(Guid userId)
    {
        if (_userIds.Contains(userId))
        {
            _logger.LogDebug("User {UserId} is already queued; not added again", userId);
            return false;
        }

        _userIds.Add(userId);

        _logger.LogInformation("User {UserId} added to queue", userId);
        _nightLog?.Record(new NightEvent { Kind = NightEventKind.SingerJoined, SingerId = userId });

        var config = await ReadRotationConfigAsync();

        await ApplyRotationAsync(config, finishedSingerId: null, joiningSingerId: userId);

        return true;
    }

    // Assumes _lock is held, for RotateQueueAsync to call it without re-entering the semaphore.
    private async Task SelectUserLockedAsync(Guid? userId, bool byHost)
    {
        SelectedUserId = userId;
        _selectedByHost = byHost;

        _logger.LogInformation("Selected user {UserId}", userId);

        await NotifyLockedAsync();
    }

    // Assumes _lock is held, for RotateQueueAsync to call it without re-entering the semaphore.
    // An empty queue still has to select nobody and notify, or the singer who just finished
    // stays cached and unsaved after leaving. The queue's own pick, not the host's: the idle-singer
    // rule spares only a singer the host chose.
    private async Task SelectFirstUserInQueueLockedAsync()
    {
        Guid? firstId = _userIds.Count > 0 ? _userIds[0] : null;

        await SelectUserLockedAsync(firstId, byHost: false);
    }

    // Never called with _lock held: publishing must not block on a handler that calls back in.
    private void PublishChanged() => _ = _broker.PublishAsync(new SingerQueueChanged());

    private class QueueCacheData
    {
        public Guid? SelectedUserId { get; set; }
        public List<Guid> UserIds { get; set; } = [];
    }
}
