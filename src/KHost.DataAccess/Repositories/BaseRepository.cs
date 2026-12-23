using System.Diagnostics;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories.Components;
using KHost.Telemetry;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

internal abstract partial class BaseRepository<T> : IRepository<T> where T : RepositoryModel
{
    private static readonly string _entityTypeName = typeof(T).Name;

    /// <summary>SQLITE_CONSTRAINT covers every constraint, so the columns have to be checked as well.</summary>
    private const int SqliteConstraintViolation = 19;

    private readonly SearchableDbSetComponent<T, DefaultContext> _searchableComponent;

    protected readonly IDbContextFactory<DefaultContext> ContextFactory;
    protected readonly ILogger Logger;
    protected readonly PaginationComponent<T> PaginationComponent;

    protected BaseRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger logger, int defaultPageSize = 50, int maxPageSize = 1000)
    {
        ContextFactory = contextFactory;
        Logger = logger;
        PaginationComponent = new(maxPageSize, defaultPageSize);
        _searchableComponent = new(ContextFactory, PaginationComponent);
    }

    /// <summary>Whether SQLite refused the save because it broke the unique index on
    /// <paramref name="columns"/>, named as SQLite's message names them (<c>"Venues.Name"</c>,
    /// <c>"Table.A, Table.B"</c>). A repository turns that into a <c>KHostException</c> the host can
    /// read; an untranslated <see cref="DbUpdateException"/> reaches Blazor as an unhandled error.</summary>
    protected static bool IsUniqueViolation(DbUpdateException ex, string columns)
        => ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraintViolation } sqlite
           && sqlite.Message.Contains(columns, StringComparison.Ordinal);

    /// <summary>What one of these is called in a sentence: "There is already a <i>venue</i> called …".</summary>
    protected virtual string Noun => _entityTypeName.Replace("KHost", "").ToLowerInvariant();

    /// <summary>The middle of the reference code: KH-<i>VENUE</i>-NAME-TAKEN.</summary>
    protected virtual string ReferenceName => _entityTypeName.Replace("KHost", "").ToUpperInvariant();

    /// <summary>What to do about a value already in use.</summary>
    protected virtual string TakenSuggestion(string field) => $"Pick a {field.ToLowerInvariant()} no other {Noun} uses.";

    /// <summary>A save refused because one of the entity's unique columns already holds its value,
    /// said as the host can act on it and against the field it names; null for any other failure.</summary>
    /// <remarks>Every table gets this from here, so a new unique column needs no code of its own. A
    /// folded column (<c>NameFolded</c>) is reported as the field it folds. A column the entity has no
    /// property for (a join key), or its own key, is not the host's to correct and stays untranslated.</remarks>
    protected KHostException? Taken(DbUpdateException ex, T entity)
    {
        if (ex.InnerException is not SqliteException { SqliteErrorCode: SqliteConstraintViolation } sqlite)
            return null;

        var failed = UniqueColumn().Match(sqlite.Message);
        if (!failed.Success)
            return null;

        var column = failed.Groups["column"].Value;
        var field = column.EndsWith(EntityFolding.FoldedSuffix, StringComparison.Ordinal) ? column[..^EntityFolding.FoldedSuffix.Length] : column;
        // The key clashing is a program error, not a value the host chose.
        if (field == nameof(RepositoryModel.Id) || typeof(T).GetProperty(field)?.GetValue(entity) is not { } value)
            return null;

        var whatHappened = field == "Name"
            ? $"There is already a {Noun} called “{value}”."
            : $"There is already a {Noun} with that {field.ToLowerInvariant()}.";

        return new KHostException(whatHappened, TakenSuggestion(field), $"KH-{ReferenceName}-{field.ToUpperInvariant()}-TAKEN", ex)
        {
            Field = field,
        };
    }

    /// <summary><paramref name="refusal"/>, logged as one line: the host reads it under the field, so
    /// the log needs no stack (EF's own errors for it are left out, <see cref="RefusedSaveLogging"/>).</summary>
    /// <remarks>Throw it from a save made inside <see cref="RefusedSaveLogging.Refusing"/>.</remarks>
    protected KHostException Refused(KHostException refusal)
    {
        Logger.LogInformation("Refused: {WhatHappened} ({ReferenceCode})", refusal.WhatHappened, refusal.ReferenceCode);
        return refusal;
    }

    /// <summary>SQLite's "UNIQUE constraint failed: Table.Column[, Table.Column…]": the first column.</summary>
    [GeneratedRegex(@"UNIQUE constraint failed: \w+\.(?<column>\w+)")]
    private static partial Regex UniqueColumn();

    public virtual async Task<T> CreateAsync(T entity)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        context.Set<T>().Add(entity);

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
            Logger.LogError(ex, "EF SaveChanges failed creating {EntityType}", _entityTypeName);
            throw;
        }

        Logger.LogDebug("Created {EntityType} {EntityId}", _entityTypeName, entity.Id);
        return entity;
    }

    public virtual async Task<T?> ReadAsync(Guid id)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        return await context.Set<T>().FirstOrDefaultAsync(e => e.Id == id);
    }

    public virtual async Task UpdateAsync(T entity)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        context.Set<T>().Update(entity);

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
            Logger.LogError(ex, "EF SaveChanges failed updating {EntityType} {EntityId}", _entityTypeName, entity.Id);
            throw;
        }

        Logger.LogDebug("Updated {EntityType} {EntityId}", _entityTypeName, entity.Id);
    }

    public virtual async Task<bool> DeleteAsync(Guid id)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        // Tracked on purpose: the app's contexts default to no tracking, and removing an untracked
        // row whose JSON holds a list (a venue's screen layout) throws on the list's hidden keys.
        var entity = await context.Set<T>().AsTracking().FirstOrDefaultAsync(e => e.Id == id);

        if (entity is null)
        {
            Logger.LogInformation("DeleteAsync<{EntityType}>({EntityId}) — entity not found", _entityTypeName, id);
            return false;
        }

        context.Set<T>().Remove(entity);

        try
        {
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "EF SaveChanges failed deleting {EntityType} {EntityId}", _entityTypeName, id);
            throw;
        }

        Logger.LogDebug("Deleted {EntityType} {EntityId}", _entityTypeName, id);
        return true;
    }

    public virtual async Task<PaginatedResult<T>> ReadAllAsync(int pageNumber = 1, int pageSize = 0)
    {
        return await ReadAllAsync(pageNumber, pageSize, sort: null);
    }

    public virtual async Task<PaginatedResult<T>> ReadAllAsync(int pageNumber, int pageSize, SortDescriptor? sort)
    {
        using var context = await ContextFactory.CreateDbContextAsync();

        var totalCount = await context.Set<T>().CountAsync();

        var items = await PaginationComponent
            .Paginate(ApplySort(context.Set<T>(), sort), pageNumber, pageSize)
            .ToListAsync();

        return PaginationComponent.BuildResult(items, totalCount, pageNumber, pageSize);
    }

    /// <summary>How this repository folds text. Media adds stylisations; everything else does not.</summary>
    protected virtual Func<string?, string> Folder => EntityFolding.Fold;

    /// <summary>Builds a contains-pattern for a folded column, folding the query the same way.</summary>
    /// <remarks>Escapes LIKE's own wildcards, so a singer called "50%" searches for itself.</remarks>
    protected string FoldedContainsPattern(string query)
    {
        var folded = Folder(query)
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");

        return $"%{folded}%";
    }

    public virtual async Task<bool> HasAnyAsync()
    {
        using var context = await ContextFactory.CreateDbContextAsync();
        return await context.Set<T>().AnyAsync();
    }

    /// <summary>Runs one text search through <paramref name="filter"/>, timed and recorded.</summary>
    /// <remarks>For a subclass that implements <see cref="ISearchable{T}"/>; this class offers none.</remarks>
    protected async Task<PaginatedResult<T>> SearchFilteredAsync(string query, int pageNumber, int pageSize, SortDescriptor? sort,
        Func<IQueryable<T>, IQueryable<T>> filter)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await _searchableComponent.SearchAsync(pageNumber, pageSize, q => ApplySort(filter(q), sort));
            Logger.LogDebug("SearchAsync<{EntityType}> q={Query} sort={Sort} elapsed={ElapsedMs}ms results={ResultCount}",
                _entityTypeName, query, sort?.Column, sw.ElapsedMilliseconds, result.TotalCount);
            return result;
        }
        finally
        {
            KHostMetrics.SearchDuration.Record(sw.ElapsedMilliseconds,
                new KeyValuePair<string, object?>("entity", _entityTypeName),
                new KeyValuePair<string, object?>("used_fts", false));
        }
    }

    protected abstract IReadOnlyDictionary<string, Expression<Func<T, object>>> SortColumns { get; }
    protected abstract Expression<Func<T, object>> DefaultSortExpression { get; }
    protected virtual bool DefaultSortDescending => false;

    protected IQueryable<T> ApplySort(IQueryable<T> queryable, SortDescriptor? sort)
    {
        Expression<Func<T, object>> expr;
        bool descending;

        if (sort is not null && SortColumns.TryGetValue(sort.Column, out var colExpr))
        {
            expr = colExpr;
            descending = sort.Descending;
        }
        else
        {
            expr = DefaultSortExpression;
            descending = DefaultSortDescending;
        }

        return descending ? queryable.OrderByDescending(expr) : queryable.OrderBy(expr);
    }
}
