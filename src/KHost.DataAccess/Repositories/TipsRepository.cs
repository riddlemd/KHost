namespace KHost.DataAccess.Repositories;

using System.Linq.Expressions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

internal class TipsRepository : BaseSearchableRepository<Tip>, ITipsRepository
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<Tip, object>>> _sortColumns =
        new Dictionary<string, Expression<Func<Tip, object>>>
        {
            ["createdDate"] = t => t.CreatedDate,
            ["amount"] = t => t.AmountInCents,
            ["paymentMethod"] = t => t.PaymentMethod,
        };

    public TipsRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<BaseRepository<Tip>> logger)
        : base(contextFactory, logger)
    {
    }

    public async Task<IReadOnlyList<Tip>> GetByUserIdAsync(Guid userId)
    {
        using var context = await ContextFactory.CreateDbContextAsync();
        return await context.Tips
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedDate)
            .ToListAsync();
    }

    public async Task<int> GetTotalInCentsByUserIdAsync(Guid userId, DateTime? from = null, DateTime? to = null)
    {
        using var context = await ContextFactory.CreateDbContextAsync();
        var query = context.Tips.Where(t => t.UserId == userId);
        if (from.HasValue) query = query.Where(t => t.CreatedDate >= from.Value);
        if (to.HasValue)   query = query.Where(t => t.CreatedDate <= to.Value);
        return await query.SumAsync(t => t.AmountInCents);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetTotalsInCentsByUserIdsAsync(IEnumerable<Guid> userIds)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, int>();

        using var context = await ContextFactory.CreateDbContextAsync();
        return await context.Tips
            .Where(t => ids.Contains(t.UserId))
            .GroupBy(t => t.UserId)
            .Select(group => new { UserId = group.Key, Total = group.Sum(t => t.AmountInCents) })
            .ToDictionaryAsync(row => row.UserId, row => row.Total);
    }

    protected override IReadOnlyDictionary<string, Expression<Func<Tip, object>>> SortColumns => _sortColumns;
    protected override Expression<Func<Tip, object>> DefaultSortExpression => t => t.CreatedDate;
    protected override bool DefaultSortDescending => true;

    protected override IQueryable<Tip> ApplySearchFilters(IQueryable<Tip> queryable, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return queryable;

        return queryable.Where(t => EF.Functions.Like(EF.Property<string>(t, EntityFolding.NotesFolded), FoldedContainsPattern(query), "\\"));
    }
}
