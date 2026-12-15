using System.Linq.Expressions;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

internal class VenuesRepository : BaseSearchableRepository<Venue>, IVenuesRepository
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<Venue, object>>> _sortColumns =
        new Dictionary<string, Expression<Func<Venue, object>>>
        {
            ["name"] = v => v.NameFolded,
            ["enabled"] = v => v.Enabled,
        };

    public VenuesRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<BaseRepository<Venue>> logger)
        : base(contextFactory, logger)
    {
    }

    protected override IReadOnlyDictionary<string, Expression<Func<Venue, object>>> SortColumns => _sortColumns;
    protected override Expression<Func<Venue, object>> DefaultSortExpression => v => v.NameFolded;

    /// <summary>The console saves a venue it read earlier, so nothing tracks it. Attaching it with
    /// <c>Update</c> fails once its settings hold a list (the screen layout's components): EF keys
    /// each item in a JSON list by a hidden position it only knows for items it loaded. So load the
    /// stored venue, copy the edited fields on, and hand it the edited settings whole; EF then writes
    /// the settings JSON afresh.</summary>
    public override async Task UpdateAsync(Venue entity)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // Tracked on purpose: the app's contexts default to no tracking, and an untracked load
        // would make this save write nothing, silently.
        var stored = await context.Set<Venue>().AsTracking().FirstOrDefaultAsync(v => v.Id == entity.Id);
        if (stored is null)
        {
            // Not there to replace: keep the base behaviour (EF reports the missing row).
            await base.UpdateAsync(entity);
            return;
        }

        context.Entry(stored).CurrentValues.SetValues(entity);
        stored.Settings = entity.Settings;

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
            Logger.LogError(ex, "EF SaveChanges failed updating Venue {EntityId}", entity.Id);
            throw;
        }

        Logger.LogDebug("Updated Venue {EntityId}", entity.Id);
    }

    protected override IQueryable<Venue> ApplySearchFilters(IQueryable<Venue> queryable, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return queryable;

        return queryable.Where(v => EF.Functions.Like(v.NameFolded, FoldedContainsPattern(query), "\\"));
    }
}
