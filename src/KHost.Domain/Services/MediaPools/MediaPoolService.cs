using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.MediaPools;

public class MediaPoolService : BaseSearchableRepositoryService<MediaPool, IMediaPoolRepository>, IMediaPoolService
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly IMessageBroker _broker;
    private readonly Dictionary<Guid, PoolSelectionState> _selectionStates = [];
    private readonly IVenuesService _venues;
    private readonly Random _random;

    public MediaPoolService(
        ILogger<MediaPoolService> logger,
        IMediaPoolRepository repository,
        IVenuesService venues,
        IMessageBroker broker,
        Random? random = null)
        : base(logger, repository, broker, new MediaPoolsChanged())
    {
        _venues = venues;
        _broker = broker;
        _random = random ?? Random.Shared;
    }

    /// <summary>Also forgets the pool on every venue that named it.</summary>
    /// <remarks>Left in place, the venue dialog shows "none" over an id it cannot clear.</remarks>
    public override async Task<bool> DeleteAsync(Guid id)
    {
        if (!await base.DeleteAsync(id))
            return false;

        var venues = await _venues.ReadAllAsync();

        foreach (var venue in venues.Items.Where(v => v.Settings.AdPoolId == id || v.Settings.BreakMusicPoolId == id))
        {
            if (venue.Settings.AdPoolId == id)
                venue.Settings.AdPoolId = null;

            if (venue.Settings.BreakMusicPoolId == id)
                venue.Settings.BreakMusicPoolId = null;

            await _venues.UpdateAsync(venue);
        }

        return true;
    }

    public Task<MediaPool?> ReadWithEntriesAsync(Guid id) => Repository.ReadWithEntriesAsync(id);

    public Task<IReadOnlyList<MediaPool>> ReadAllWithEntriesAsync(PoolPurpose purpose, Guid? venueId)
        => Repository.ReadAllWithEntriesAsync(purpose, venueId);

    public Task<IReadOnlyList<MediaPool>> ReadAllWithoutEntriesAsync(PoolPurpose purpose, Guid? venueId)
        => Repository.ReadAllWithoutEntriesAsync(purpose, venueId);

    public async Task<bool> ReplaceEntriesAsync(Guid poolId, IReadOnlyList<MediaPoolEntry> entries)
    {
        var pool = await Repository.ReadWithEntriesAsync(poolId);

        if (pool is null)
            return false;

        // Checked against the edit rather than what is stored: the entries being saved are the
        // ones that could close a loop.
        var edited = new MediaPool
        {
            Id = pool.Id,
            Name = pool.Name,
            Purpose = pool.Purpose,
            Entries = [.. entries],
        };

        var siblings = await Repository.ReadAllWithEntriesAsync(pool.Purpose, pool.VenueId);

        if (MediaPoolCycles.CreatesCycle(edited, siblings.ToDictionary(p => p.Id)))
        {
            Logger.LogWarning("Refused pool {PoolId} entries: they would let the pool reach itself", poolId);
            return false;
        }

        await Repository.ReplaceEntriesAsync(poolId, entries);

        ResetSelection(poolId);

        _broker.Announce(new MediaPoolsChanged());

        return true;
    }

    public async Task<MediaPoolEntry?> SelectNextAsync(Guid poolId, Guid? venueId)
    {
        var pool = await Repository.ReadWithEntriesAsync(poolId);

        if (pool is null)
            return null;

        var pools = await Repository.ReadAllWithEntriesAsync(pool.Purpose, venueId);
        var byId = pools.ToDictionary(p => p.Id);

        // The root is read separately and may be scoped to another venue, so it is added rather
        // than assumed present. Selection would otherwise stop at a pool it cannot resolve.
        byId[pool.Id] = pool;

        await _lock.WaitAsync();
        try
        {
            if (!_selectionStates.TryGetValue(poolId, out var state))
                _selectionStates[poolId] = state = new PoolSelectionState();

            return MediaPoolSelector.SelectNext(pool, byId, state, _random);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<PaginatedResult<MediaPool>> SearchAsync(string query, int pageNumber, int pageSize, SortDescriptor? sort, MediaPoolSearchOptions? options)
        => Repository.SearchAsync(query, pageNumber, pageSize, sort, options);

    public void ResetSelection(Guid poolId)
    {
        _lock.Wait();
        try
        {
            _selectionStates.Remove(poolId);
        }
        finally
        {
            _lock.Release();
        }
    }
}
