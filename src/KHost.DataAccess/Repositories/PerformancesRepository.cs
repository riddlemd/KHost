using System.Linq.Expressions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

internal class PerformancesRepository : BaseRepository<Performance>, IPerformancesRepository
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<Performance, object>>> _sortColumns =
        new Dictionary<string, Expression<Func<Performance, object>>>
        {
            ["createdDate"] = p => p.CreatedDate,
            ["queuePosition"] = p => p.QueuePosition ?? 0,
        };

    public PerformancesRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<BaseRepository<Performance>> logger)
        : base(contextFactory, logger)
    {
    }

    public async Task<int> ReadNextQueuePositionForSingerAsync(Guid singerId)
    {
        using var context = await ContextFactory.CreateDbContextAsync();
        var max = await context.Set<Performance>()
            .Where(p => p.SingerId == singerId)
            .MaxAsync(p => p.QueuePosition);
        return (max ?? 0) + 1;
    }

    public async Task<Performance?> ReadSingersNextPerformanceAsync(Guid singerId)
    {
        using var context = await ContextFactory.CreateDbContextAsync();
        return await context.Set<Performance>()
            .Where(p => p.SingerId == singerId && p.QueuePosition.HasValue)
            .OrderBy(p => p.QueuePosition)
            .FirstOrDefaultAsync();
    }

    public async Task<List<Performance>> ReadQueuedAsync()
    {
        using var context = await ContextFactory.CreateDbContextAsync();
        return await context.Set<Performance>()
            .Where(p => p.QueuePosition != null)
            .OrderBy(p => p.QueuePosition)
            .ToListAsync();
    }

    public override Task<PaginatedResult<Performance>> ReadAllAsync(int pageNumber = 1, int pageSize = 0)
        => ReadAllAsync(pageNumber, pageSize, PerformanceFilter.All);

    public async Task<PaginatedResult<Performance>> ReadAllAsync(int pageNumber = 0, int pageSize = 0, PerformanceFilter filter = PerformanceFilter.Queued)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        var query = ApplyFilter(context.Set<Performance>(), filter)
            .OrderBy(p => p.QueuePosition);

        var totalCount = await query.CountAsync();

        var items = await PaginationComponent
            .Paginate(query, pageNumber, pageSize)
            .ToListAsync();

        return PaginationComponent.BuildResult(items, totalCount, pageNumber, pageSize);
    }

    public async Task<PaginatedResult<Performance>> ReadBySingerIdAsync(Guid singerId, int pageNumber = 0, int pageSize = 0, PerformanceFilter filter = PerformanceFilter.UnQueued, DateTime? startDate = null)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        var query = context.Set<Performance>()
            .Where(p => p.SingerId == singerId);

        if (startDate is { } from)
            query = query.Where(p => p.CreatedDate >= from);

        query = ApplyFilter(query, filter);

        query = query.OrderByDescending(p => p.CreatedDate);

        var totalCount = await query.CountAsync();

        var items = await PaginationComponent
            .Paginate(query, pageNumber, pageSize)
            .ToListAsync();

        return PaginationComponent.BuildResult(items, totalCount, pageNumber, pageSize);
    }

    // One grouped query rather than one per singer: rotation asks for the whole queue on every
    // finish, so a per-singer read was a round trip per person each time.
    public async Task<IReadOnlyDictionary<Guid, int>> CountSungSinceAsync(IEnumerable<Guid> singerIds, DateTime since)
    {
        var ids = singerIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, int>();

        using var context = await ContextFactory.CreateDbContextAsync();

        var query = context.Set<Performance>()
            .Where(p => ids.Contains(p.SingerId) && p.CreatedDate >= since);

        query = ApplyFilter(query, PerformanceFilter.UnQueued);

        var counts = await query
            .GroupBy(p => p.SingerId)
            .Select(g => new { SingerId = g.Key, Count = g.Count() })
            .ToListAsync();

        return counts.ToDictionary(c => c.SingerId, c => c.Count);
    }

    public async Task<IReadOnlyDictionary<Guid, DateTime>> ReadLastSungBySingersAsync(IEnumerable<Guid> singerIds)
    {
        var ids = singerIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, DateTime>();

        using var context = await ContextFactory.CreateDbContextAsync();

        var query = context.Set<Performance>()
            .Where(p => ids.Contains(p.SingerId));

        query = ApplyFilter(query, PerformanceFilter.UnQueued);

        var last = await query
            .GroupBy(p => p.SingerId)
            .Select(g => new { SingerId = g.Key, LastSungOn = g.Max(p => p.CreatedDate) })
            .ToListAsync();

        return last.ToDictionary(l => l.SingerId, l => l.LastSungOn);
    }

    public async Task<DateTime?> ReadLastSungAtAsync(Guid mediaId)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        var query = ApplyFilter(context.Set<Performance>().Where(p => p.MediaId == mediaId), PerformanceFilter.UnQueued);

        // The max in SQL: the duplicate-song warning asks on every enqueue, and a popular song's
        // whole history is a lot of rows to load for one date.
        return await query.MaxAsync(p => (DateTime?)p.CreatedDate);
    }

    public async Task<IReadOnlyList<RecentVenueVisit>> ReadRecentVenueVisitsBySingerAsync(Guid singerId, int count)
    {
        if (count <= 0)
            return [];

        using var context = await ContextFactory.CreateDbContextAsync();

        var query = context.Set<Performance>()
            .Where(p => p.SingerId == singerId && p.VenueId != null);

        query = ApplyFilter(query, PerformanceFilter.UnQueued);

        // Ordered by each venue's last visit, not raw dates, so a frequent venue doesn't push out others.
        // Projected into an anonymous type; RecentVenueVisit itself doesn't translate over a GroupBy.
        var visits = await query
            .GroupBy(p => p.VenueId!.Value)
            .Select(g => new { VenueId = g.Key, LastSungOn = g.Max(p => p.CreatedDate) })
            .OrderByDescending(v => v.LastSungOn)
            .Take(count)
            .ToListAsync();

        return [.. visits.Select(v => new RecentVenueVisit(v.VenueId, v.LastSungOn))];
    }

    public async Task<IReadOnlyDictionary<Guid, RecentVenueVisit>> ReadLastVenueBySingersAsync(IEnumerable<Guid> singerIds)
    {
        var ids = singerIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, RecentVenueVisit>();

        using var context = await ContextFactory.CreateDbContextAsync();

        var query = context.Set<Performance>()
            .Where(p => ids.Contains(p.SingerId) && p.VenueId != null);

        query = ApplyFilter(query, PerformanceFilter.UnQueued);

        // Grouped by the pair so the aggregate stays in SQL, then reduced per singer here: one row
        // per venue a singer has visited is a handful, where their performances are not.
        var visits = await query
            .GroupBy(p => new { p.SingerId, VenueId = p.VenueId!.Value })
            .Select(g => new { g.Key.SingerId, g.Key.VenueId, LastSungOn = g.Max(p => p.CreatedDate) })
            .ToListAsync();

        return visits
            .GroupBy(v => v.SingerId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(v => v.LastSungOn)
                      .Select(v => new RecentVenueVisit(v.VenueId, v.LastSungOn))
                      .First());
    }

    public async Task<PaginatedResult<Performance>> ReadByMediaIdAsync(Guid mediaId, int pageNumber = 0, int pageSize = 0, PerformanceFilter filter = PerformanceFilter.UnQueued)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        var query = context.Set<Performance>()
            .Where(p => p.MediaId == mediaId);

        query = ApplyFilter(query, filter);

        query = query.OrderByDescending(p => p.CreatedDate);

        var totalCount = await query.CountAsync();

        var items = await PaginationComponent
            .Paginate(query, pageNumber, pageSize)
            .ToListAsync();

        return PaginationComponent.BuildResult(items, totalCount, pageNumber, pageSize);
    }

    public async Task DeleteAllQueuedAsync()
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        await context.Set<Performance>()
            .Where(p => p.QueuePosition.HasValue)
            .ExecuteDeleteAsync();
    }

    internal static IQueryable<Performance> ApplyFilter(IQueryable<Performance> query, PerformanceFilter filter)
    {
        bool wantQueued   = filter.HasFlag(PerformanceFilter.Queued);
        bool wantUnQueued = filter.HasFlag(PerformanceFilter.UnQueued);

        if (wantQueued && !wantUnQueued)
            return query.Where(p => p.QueuePosition != null);

        if (!wantQueued && wantUnQueued)
            return query.Where(p => p.QueuePosition == null);

        return query;
    }

    protected override IReadOnlyDictionary<string, Expression<Func<Performance, object>>> SortColumns => _sortColumns;
    protected override Expression<Func<Performance, object>> DefaultSortExpression => p => p.CreatedDate;
    protected override bool DefaultSortDescending => true;
}
