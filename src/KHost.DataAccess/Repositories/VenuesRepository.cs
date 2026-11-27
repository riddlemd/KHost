using System.Linq.Expressions;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.Data.Sqlite;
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

    /// <summary>SQLITE_CONSTRAINT covers every constraint, so the column has to be checked as well.</summary>
    private const int SqliteConstraintViolation = 19;

    private const string NameIndex = "Venues.Name";

    // Translated here, as for singers: the constraint is a fact of this layer, and an untranslated
    // DbUpdateException reaches Blazor as an unhandled exception and puts up the console's error bar.
    public override async Task<Venue> CreateAsync(Venue entity)
    {
        try
        {
            return await base.CreateAsync(entity);
        }
        catch (DbUpdateException ex) when (IsNameTaken(ex))
        {
            throw NameTaken(entity.Name, ex);
        }
    }

    private static bool IsNameTaken(DbUpdateException ex)
        => ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraintViolation } sqlite
           && sqlite.Message.Contains(NameIndex, StringComparison.Ordinal);

    private static KHostException NameTaken(string name, Exception inner)
        => new($"There is already a venue called “{name}”.",
               "Pick a name no other venue uses.",
               "KH-VENUE-NAME-TAKEN",
               inner);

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
            try
            {
                await base.UpdateAsync(entity);
            }
            catch (DbUpdateException ex) when (IsNameTaken(ex))
            {
                throw NameTaken(entity.Name, ex);
            }
            return;
        }

        context.Entry(stored).CurrentValues.SetValues(entity);
        stored.Settings = entity.Settings;

        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsNameTaken(ex))
        {
            throw NameTaken(entity.Name, ex);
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
