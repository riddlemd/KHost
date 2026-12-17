using System.Linq.Expressions;
using KHost.Abstractions.Exceptions;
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

    /// <summary>Writes the playlist row alone; its lines are <see cref="ReplaceEntriesAsync"/>'s.</summary>
    /// <remarks>The base update attaches the whole graph, so a line the editor had just added (its id
    /// already set) went out as an UPDATE of a row that did not exist and the save failed whole.
    /// The venue scope stays as stored: the editor builds a fresh pool and knows nothing of it.</remarks>
    public override async Task UpdateAsync(MediaPool entity)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // Tracked on purpose: the app's contexts default to no tracking, and an untracked load
        // would make this save write nothing, silently.
        var stored = await context.MediaPools.AsTracking().FirstOrDefaultAsync(p => p.Id == entity.Id);
        if (stored is null)
        {
            // Not there to update: keep the base behaviour (EF reports the missing row).
            await base.UpdateAsync(entity);
            return;
        }

        // Scalars only: SetValues never touches the Entries navigation.
        context.Entry(stored).CurrentValues.SetValues(entity);
        context.Entry(stored).Property(p => p.VenueId).IsModified = false;

        try
        {
            using var refusing = RefusedSaveLogging.Refusing();
            await context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (Taken(ex, entity) is { } taken)
        {
            throw Refused(taken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "EF SaveChanges failed updating MediaPool {EntityId}", entity.Id);
            throw;
        }

        Logger.LogDebug("Updated MediaPool {EntityId}", entity.Id);
    }

    /// <summary>Refuses a playlist another playlist contains, naming those playlists.</summary>
    /// <remarks>The nested line's foreign key is Restrict, so the delete would fail anyway, but as a
    /// raw <see cref="DbUpdateException"/> the console can only call unexpected.</remarks>
    public override async Task<bool> DeleteAsync(Guid id)
    {
        using (var context = await ContextFactory.CreateDbContextAsync())
        {
            var holders = await context.MediaPoolEntries
                .Where(e => e.ChildPoolId == id)
                .Join(context.MediaPools, e => e.MediaPoolId, p => p.Id, (_, p) => p.Name)
                .Distinct()
                .OrderBy(name => name)
                .ToListAsync();

            if (holders.Count > 0)
            {
                var name = await context.MediaPools.Where(p => p.Id == id).Select(p => p.Name).FirstAsync();
                var inside = string.Join(" and ", holders.Select(h => $"“{h}”"));
                var playlist = holders.Count == 1 ? "playlist" : "playlists";
                throw Refused(new KHostException(
                    $"“{name}” is inside the {playlist} {inside}, so it was not deleted.",
                    $"Take it out of {inside} first.",
                    "KH-PLAYLIST-IN-USE"));
            }
        }

        return await base.DeleteAsync(id);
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
