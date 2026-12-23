using KHost.Abstractions.Models;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a group with every column filled and a member, against a
/// migrated database (which also holds the three built-in groups). Each write is read back through a
/// new context; each update and delete starts from a group read earlier.</summary>
[Trait("Category", "Database")]
public class UserGroupsRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-groups-crud");
    private readonly UserGroupsRepository _repository;
    private readonly UsersRepository _users;

    public UserGroupsRepositoryCrudTests()
    {
        _repository = new UserGroupsRepository(_database, NullLogger<BaseRepository<KHostUserGroup>>.Instance);
        _users = new UsersRepository(_database, NullLogger<BaseRepository<KHostUser>>.Instance);
    }

    public void Dispose() => _database.Dispose();

    private static KHostUserGroup NewGroup(int seed = 1) => FullyFilled.Fill(new KHostUserGroup { Name = "" }, seed);

    /// <summary>A group and one member, the membership written through the repository's own call.</summary>
    private async Task<(KHostUserGroup Group, KHostUser Member)> CreateWithAMemberAsync(int seed = 1)
    {
        var group = await _repository.CreateAsync(NewGroup(seed));
        var member = await _users.CreateAsync(new KHostUser { Name = $"Member {seed}" });
        await _repository.AddUserToGroupAsync(member.Id, group.Id);
        return (group, member);
    }

    [Fact]
    public async Task CreateAsync_AFullyFilledGroupWithAMember_ReadsBackEveryColumnAndTheMember()
    {
        var (group, member) = await CreateWithAMemberAsync();

        FullyFilled.AssertSame(group, (await _repository.ReadAsync(group.Id))!);
        Assert.Equal(member.Id, Assert.Single(await _repository.GetAllUsersInGroupAsync(group.Id)).Id);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledGroupReadEarlier_SavesEveryColumnAndKeepsItsMember()
    {
        var (group, member) = await CreateWithAMemberAsync();
        var edited = FullyFilled.Fill((await _repository.ReadAsync(group.Id))!, seed: 2);

        await _repository.UpdateAsync(edited);

        FullyFilled.AssertSame(edited, (await _repository.ReadAsync(group.Id))!);
        Assert.True(await _repository.IsUserInGroupAsync(member.Id, group.Id));
        Assert.Equal(group.Id, Assert.Single((await _repository.SearchAsync(edited.Name)).Items).Id);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledGroupReadEarlier_EndsItsMembershipsAndKeepsItsMembers()
    {
        var (keep, keptMember) = await CreateWithAMemberAsync(seed: 3);
        var (group, member) = await CreateWithAMemberAsync();
        var read = (await _repository.ReadAsync(group.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(group.Id));
        Assert.Empty((await _users.ReadAsync(member.Id))!.Groups);
        using var context = _database.CreateDbContext();
        Assert.False(await context.Set<UserGroupMembership>().AnyAsync(m => m.GroupId == group.Id));
        FullyFilled.AssertSame(keep, (await _repository.ReadAsync(keep.Id))!);
        Assert.True(await _repository.IsUserInGroupAsync(keptMember.Id, keep.Id));
    }
}
