using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Runs against real SQLite; every other caller mocks this, leaving the EF join untested.</summary>
[Trait("Category", "Database")]
public class UserGroupsRepositoryTests : IDisposable
{
    private static readonly Guid Group = KHostUserGroup.AdminGroupId;

    private readonly SqliteTestDatabase _database = new();
    private readonly UserGroupsRepository _repository;

    public UserGroupsRepositoryTests()
        => _repository = new UserGroupsRepository(_database, NullLogger<BaseRepository<KHostUserGroup>>.Instance);

    /// <summary>A group name already in use is the host's to correct: said plainly, against the Name
    /// field, rather than as a database error that closes Edit Group.</summary>
    [Fact]
    public async Task CreateAsync_ATakenName_IsRefusedAgainstTheName()
    {
        await _repository.CreateAsync(new KHostUserGroup { Name = "Staff" });

        var taken = await Assert.ThrowsAsync<KHostException>(() => _repository.CreateAsync(new KHostUserGroup { Name = "Staff" }));

        Assert.Equal("There is already a group called “Staff”.", taken.WhatHappened);
        Assert.Equal("KH-GROUP-NAME-TAKEN", taken.ReferenceCode);
        Assert.Equal("Name", taken.Field);
    }

    [Fact]
    public async Task UpdateAsync_RenamingOntoATakenName_IsRefusedAgainstTheName()
    {
        await _repository.CreateAsync(new KHostUserGroup { Name = "Staff" });
        var crew = await _repository.CreateAsync(new KHostUserGroup { Name = "Friday crew" });
        crew.Name = "Staff";

        var taken = await Assert.ThrowsAsync<KHostException>(() => _repository.UpdateAsync(crew));

        Assert.Equal("Name", taken.Field);
        Assert.Equal("Friday crew", (await _repository.ReadAsync(crew.Id))!.Name);
    }

    [Fact]
    public async Task AddUserToGroupAsync_MakesTheUserAMember()
    {
        var user = User("Mike");
        await _database.SeedAsync(user);

        await _repository.AddUserToGroupAsync(user.Id, Group);

        Assert.True(await _repository.IsUserInGroupAsync(user.Id, Group));
    }

    [Fact]
    public async Task IsUserInGroupAsync_ANonMember_IsFalse()
    {
        var user = User("Mike");
        await _database.SeedAsync(user);

        Assert.False(await _repository.IsUserInGroupAsync(user.Id, Group));
    }

    [Fact]
    public async Task AddUserToGroupAsync_CalledTwice_IsIdempotent()
    {
        var user = User("Mike");
        await _database.SeedAsync(user);

        await _repository.AddUserToGroupAsync(user.Id, Group);
        // Without the exists-guard the second insert collides on the composite primary key.
        await _repository.AddUserToGroupAsync(user.Id, Group);

        Assert.Single(await _repository.GetAllUsersInGroupAsync(Group));
    }

    [Fact]
    public async Task RemoveUserFromGroupAsync_EndsTheMembership()
    {
        var user = User("Mike");
        await _database.SeedAsync(user);
        await _repository.AddUserToGroupAsync(user.Id, Group);

        await _repository.RemoveUserFromGroupAsync(user.Id, Group);

        Assert.False(await _repository.IsUserInGroupAsync(user.Id, Group));
    }

    /// <summary>A double-click on the Regular toggle removes twice; the second must not throw.</summary>
    [Fact]
    public async Task RemoveUserFromGroupAsync_ANonMember_IsIdempotent()
    {
        var user = User("Mike");
        await _database.SeedAsync(user);
        await _repository.AddUserToGroupAsync(user.Id, Group);
        await _repository.RemoveUserFromGroupAsync(user.Id, Group);

        await _repository.RemoveUserFromGroupAsync(user.Id, Group);

        Assert.False(await _repository.IsUserInGroupAsync(user.Id, Group));
    }

    [Fact]
    public async Task GetAllUsersInGroupAsync_ReturnsMembersAndNotOutsiders()
    {
        var member = User("Member");
        var outsider = User("Outsider");
        await _database.SeedAsync(member, outsider);
        await _repository.AddUserToGroupAsync(member.Id, Group);

        var users = await _repository.GetAllUsersInGroupAsync(Group);

        Assert.Equal("Member", Assert.Single(users).Name);
    }

    [Fact]
    public async Task GetAllUsersInGroupAsync_LoadsEachMembersGroups()
    {
        var user = User("Mike");
        await _database.SeedAsync(user);
        await _repository.AddUserToGroupAsync(user.Id, Group);

        var loaded = Assert.Single(await _repository.GetAllUsersInGroupAsync(Group));

        // The Include is the point: without it a returned user carries no groups at all.
        Assert.Contains(loaded.Groups, g => g.Id == Group);
    }

    private static KHostUser User(string name) => new() { Name = name };

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }
}
