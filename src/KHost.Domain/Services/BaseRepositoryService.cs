using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging;
using KHost.Common.Repositories;

namespace KHost.Domain.Services;

public abstract class BaseRepositoryService<TClass, TRepository> : BaseService, IRepositoryService<TClass>
    where TClass : RepositoryModel
    where TRepository : IRepository<TClass>
{
    protected readonly TRepository Repository;

    // Supplied rather than named here: the CRUD below is generic over TClass and cannot say which
    // of the library, the venues or the users just moved.
    private readonly IMessageBroker _broker;
    private readonly object _changeMessage;

    /// <summary>What this service's rows are called in a log line, when the host ships built-in rows
    /// of them (<see cref="RepositoryModels.IsBuiltIn"/>) that <see cref="DeleteAsync"/> must refuse;
    /// null, the default, when it ships none.</summary>
    protected virtual string? BuiltInKind => null;

    protected BaseRepositoryService(ILogger logger, TRepository repository, IMessageBroker broker,
        object changeMessage)
        : base(logger)
    {
        Repository = repository;
        _broker = broker;
        _changeMessage = changeMessage;
    }

    public virtual async Task<TClass> CreateAsync(TClass entity)
    {
        var savedEntity = await Repository.CreateAsync(entity);

        _broker.Announce(_changeMessage);

        return savedEntity;
    }

    public virtual async Task<TClass?> ReadAsync(Guid id)
    {
        return await Repository.ReadAsync(id);
    }

    public virtual async Task UpdateAsync(TClass entity)
    {
        await Repository.UpdateAsync(entity);

        _broker.Announce(_changeMessage);
    }

    public virtual async Task<bool> DeleteAsync(Guid id)
    {
        if (BuiltInKind is { } kind && RepositoryModels.IsBuiltIn(id))
        {
            Logger.LogWarning("Refused to delete built-in {Kind} {Id}", kind, id);
            return false;
        }

        var success = await Repository.DeleteAsync(id);

        if (success)
            _broker.Announce(_changeMessage);

        return success;
    }

    public virtual async Task<PaginatedResult<TClass>> ReadAllAsync(int pageNumber = 1, int pageSize = 0)
    {
        return await Repository.ReadAllAsync(pageNumber, pageSize);
    }

    public virtual Task<PaginatedResult<TClass>> ReadAllAsync(int pageNumber, int pageSize, SortDescriptor? sort)
    {
        return Repository.ReadAllAsync(pageNumber, pageSize, sort);
    }

    // Abstract rather than forwarded: only a repository that implements ISearchable can search, so
    // each service says what search means for it (BaseSearchableRepositoryService forwards).
    public abstract Task<PaginatedResult<TClass>> SearchAsync(string query, int pageNumber = 1, int pageSize = 50);

    public abstract Task<PaginatedResult<TClass>> SearchAsync(string query, int pageNumber, int pageSize, SortDescriptor? sort);

    public virtual async Task<bool> HasAnyAsync()
    {
        return await Repository.HasAnyAsync();
    }

    // For a subclass method that changes something CRUD doesn't cover (a reorder, a dequeue):
    // the broker and the message it announces already live here.
    protected void AnnounceChange() => _broker.Announce(_changeMessage);
}
