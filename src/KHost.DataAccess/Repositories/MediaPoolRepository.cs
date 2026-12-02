using System.Linq.Expressions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

internal class MediaPoolRepository : BaseSearchableRepository<MediaPool, MediaPoolSearchOptions>, IMediaPoolRepository
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<MediaPool, object>>> _sortColumns =
        new Dictionary<string, Expression<Func<MediaPool, object>>>
        {
            ["name"] = p => EF.Property<string>(p, EntityFolding.NameFolded),
            ["purpose"] = p => p.Purpose,
        };

    public MediaPoolRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<BaseRepository<MediaPool>> logger)
        : base(contextFactory, logger)
    {
    }

    public async Task<MediaPool?> ReadWithEntriesAsync(Guid id)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.MediaPools
            .Include(p => p.Entries.OrderBy(e => e.Position))
            .FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task<IReadOnlyList<MediaPool>> ReadAllWithEntriesAsync(PoolPurpose purpose, Guid? venueId)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // A pool with no venue belongs to every venue, so it is always in scope alongside the
        // ones this venue owns.
        return await context.MediaPools
            .Where(p => p.Purpose == purpose && (p.VenueId == null || p.VenueId == venueId))
            .Include(p => p.Entries.OrderBy(e => e.Position))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<MediaPool>> ReadAllWithoutEntriesAsync(PoolPurpose purpose, Guid? venueId)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.MediaPools
            .Where(p => p.Purpose == purpose && (p.VenueId == null || p.VenueId == venueId))
            .OrderBy(p => EF.Property<string>(p, EntityFolding.NameFolded))
            .ToListAsync();
    }

    public async Task ReplaceEntriesAsync(Guid poolId, IReadOnlyList<MediaPoolEntry> entries)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        var existing = await context.MediaPoolEntries
            .Where(e => e.MediaPoolId == poolId)
            .ToListAsync();

        context.MediaPoolEntries.RemoveRange(existing);

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];

            // Position is assigned from the order handed in rather than trusted off the model:
            // the editor reorders by moving rows, and only this list knows the result.
            context.MediaPoolEntries.Add(new MediaPoolEntry
            {
                Id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id,
                MediaPoolId = poolId,
                Position = i,
                Weight = entry.Weight,
                MediaId = entry.MediaId,
                ChildPoolId = entry.ChildPoolId,

                // An ad is picture and sound together, so these travel with the line. A new column
                // needs adding here as well as to the model, and nothing complains if it is missed.
                AudioMediaId = entry.AudioMediaId,
                AudioStart = entry.AudioStart,
                Duration = entry.Duration,
            });
        }

        await context.SaveChangesAsync();
    }

    protected override IReadOnlyDictionary<string, Expression<Func<MediaPool, object>>> SortColumns => _sortColumns;
    protected override Expression<Func<MediaPool, object>> DefaultSortExpression => p => EF.Property<string>(p, EntityFolding.NameFolded);

    protected override IQueryable<MediaPool> ApplySearchFilters(IQueryable<MediaPool> queryable, string query, MediaPoolSearchOptions? options)
    {
        if (options is { } poolOptions)
        {
            if (poolOptions.Purpose is { } purpose)
                queryable = queryable.Where(p => p.Purpose == purpose);

            if (poolOptions.VenueId is { } venueId)
                queryable = queryable.Where(p => p.VenueId == null || p.VenueId == venueId);
        }

        if (string.IsNullOrWhiteSpace(query))
            return queryable;

        return queryable.Where(p => EF.Functions.Like(EF.Property<string>(p, EntityFolding.NameFolded), FoldedContainsPattern(query), "\\"));
    }
}
