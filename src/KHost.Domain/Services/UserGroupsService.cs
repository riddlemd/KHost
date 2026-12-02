using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging;
using KHost.Common.Repositories;

namespace KHost.Domain.Services;

public class UserGroupsService : BaseSearchableRepositoryService<KHostUserGroup, IUserGroupsRepository>, IUserGroupsService
{
    private readonly IMessageBroker _broker;

    public UserGroupsService(ILogger<UserGroupsService> logger, IUserGroupsRepository repository, IMessageBroker broker)
        : base(logger, repository, broker, new UserGroupsChanged())
    {
        _broker = broker;
    }

    public override async Task<bool> DeleteAsync(Guid id)
    {
        if (RepositoryModels.IsBuiltIn(id))
        {
            Logger.LogWarning("Refused to delete built-in user group {GroupId}", id);
            return false;
        }

        return await base.DeleteAsync(id);
    }

    // Membership is part of a user's details (the queue's group badges, VIP rotation), so it
    // announces UsersChanged like any other user edit; the groups themselves did not change.
    public async Task AddUserToGroupAsync(Guid userId, Guid groupId)
    {
        await Repository.AddUserToGroupAsync(userId, groupId);

        _broker.Announce(new UsersChanged());
    }

    public async Task RemoveUserFromGroupAsync(Guid userId, Guid groupId)
    {
        await Repository.RemoveUserFromGroupAsync(userId, groupId);

        _broker.Announce(new UsersChanged());
    }

    public async Task<bool> IsUserInGroupAsync(Guid userId, Guid groupId)
    {
        return await Repository.IsUserInGroupAsync(userId, groupId);
    }

    public async Task<IReadOnlyList<KHostUser>> GetAllUsersInGroupAsync(Guid groupId)
    {
        return await Repository.GetAllUsersInGroupAsync(groupId);
    }
}
