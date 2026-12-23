using KHost.Abstractions.Models;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a singer with every column filled, two groups and two linked
/// accounts, against a migrated database, the way the app writes one: the row through
/// Create/Update with its lists detached (as <c>UsersService</c> hands it over), the lists through
/// their own calls. Each write is read back through a new context; each update and delete starts
/// from a singer read earlier.</summary>
[Trait("Category", "Database")]
public class UsersRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-users-crud");
    private readonly UsersRepository _repository;
    private readonly UserGroupsRepository _groups;

    public UsersRepositoryCrudTests()
    {
        _repository = new UsersRepository(_database, NullLogger<BaseRepository<KHostUser>>.Instance);
        _groups = new UserGroupsRepository(_database, NullLogger<BaseRepository<KHostUserGroup>>.Instance);
    }

    public void Dispose() => _database.Dispose();

    private sealed record Stored(KHostUser User, KHostUserGroup[] Groups, KHostUserForeignKey[] Keys);

    private async Task<Stored> CreateFullyFilledAsync(int seed = 1)
    {
        var user = await _repository.CreateAsync(FullyFilled.Fill(new KHostUser { Name = "" }, seed));

        var groups = new[]
        {
            await _groups.CreateAsync(FullyFilled.Fill(new KHostUserGroup { Name = "" }, seed * 10)),
            await _groups.CreateAsync(FullyFilled.Fill(new KHostUserGroup { Name = "" }, seed * 10 + 1)),
        };
        foreach (var group in groups)
            await _groups.AddUserToGroupAsync(user.Id, group.Id);

        var keys = Enumerable.Range(0, 2)
            .Select(i => FullyFilled.Fill(new KHostUserForeignKey { Source = "", Key = "" }, seed * 10 + i))
            .ToArray();
        foreach (var key in keys)
        {
            key.UserId = user.Id;
            await _repository.AddForeignKeyAsync(user.Id, key.Source, key.Key, key.IsEphemeral);
        }

        return new Stored(user, groups, keys);
    }

    private static void AssertLists(Stored expected, KHostUser read)
    {
        Assert.Equal(expected.Groups.Select(g => g.Id).Order(), read.Groups.Select(g => g.Id).Order());
        foreach (var group in expected.Groups)
            FullyFilled.AssertSame(group, read.Groups.Single(g => g.Id == group.Id));

        Assert.Equal(expected.Keys.Length, read.ForeignKeys.Count);
        foreach (var key in expected.Keys)
            FullyFilled.AssertSame(key, read.ForeignKeys.Single(k => k.Key == key.Key));
    }

    [Fact]
    public async Task CreateAsync_AFullyFilledSingerWithGroupsAndAccounts_ReadsBackEveryColumnAndList()
    {
        var stored = await CreateFullyFilledAsync();

        var read = (await _repository.ReadAsync(stored.User.Id))!;
        FullyFilled.AssertSame(stored.User, read);
        AssertLists(stored, read);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledSingerReadEarlier_SavesEveryColumnAndKeepsTheLists()
    {
        var stored = await CreateFullyFilledAsync();
        var edited = FullyFilled.Fill((await _repository.ReadAsync(stored.User.Id))!, seed: 2);
        edited.Groups = [];
        edited.ForeignKeys = [];

        await _repository.UpdateAsync(edited);

        var read = (await _repository.ReadAsync(stored.User.Id))!;
        FullyFilled.AssertSame(edited, read);
        AssertLists(stored, read);
        Assert.Equal(stored.User.Id, (await _repository.FindByNameAsync(edited.Name))!.Id);
    }

    /// <summary>A singer's groups, linked accounts, tips and host settings go with them; the groups
    /// themselves, and the record of what they sang, stay.</summary>
    [Fact]
    public async Task DeleteAsync_AFullyFilledSingerReadEarlier_TakesWhatHangsOffThemAndKeepsTheRest()
    {
        var keep = await CreateFullyFilledAsync(seed: 3);
        var stored = await CreateFullyFilledAsync();
        var id = stored.User.Id;
        var tip = FullyFilled.Fill(new Tip());
        tip.UserId = id;
        var sung = FullyFilled.Fill(new Performance());
        sung.SingerId = id;
        using (var seed = _database.CreateDbContext())
        {
            seed.AddRange(tip, sung, new HostSettings { UserId = id, Overrides = "{}" });
            await seed.SaveChangesAsync();
        }

        var read = (await _repository.ReadAsync(id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(id));
        using var context = _database.CreateDbContext();
        Assert.False(await context.Set<UserGroupMembership>().AnyAsync(m => m.UserId == id));
        Assert.False(await context.UserForeignKeys.AnyAsync(k => k.UserId == id));
        Assert.False(await context.Tips.AnyAsync(t => t.UserId == id));
        Assert.False(await context.HostSettings.AnyAsync(h => h.UserId == id));
        Assert.True(await context.Performances.AnyAsync(p => p.SingerId == id));
        foreach (var group in stored.Groups)
            Assert.NotNull(await _groups.ReadAsync(group.Id));

        var kept = (await _repository.ReadAsync(keep.User.Id))!;
        FullyFilled.AssertSame(keep.User, kept);
        AssertLists(keep, kept);
    }
}
