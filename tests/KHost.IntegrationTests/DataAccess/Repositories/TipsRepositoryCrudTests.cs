using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a tip with every column filled, against a migrated database.
/// Each write is read back through a new context; each update and delete starts from a tip read
/// earlier.</summary>
[Trait("Category", "Database")]
public class TipsRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-tips-crud");
    private readonly TipsRepository _repository;
    private readonly UsersRepository _users;

    public TipsRepositoryCrudTests()
    {
        _repository = new TipsRepository(_database, NullLogger<BaseRepository<Tip>>.Instance);
        _users = new UsersRepository(_database, NullLogger<BaseRepository<KHostUser>>.Instance);
    }

    public void Dispose() => _database.Dispose();

    /// <summary>A tip names a real singer: the column has a foreign key.</summary>
    private async Task<Tip> NewTipAsync(int seed = 1)
    {
        var singer = await _users.CreateAsync(new KHostUser { Name = $"Tipper {seed}" });
        var tip = FullyFilled.Fill(new Tip(), seed);
        tip.UserId = singer.Id;
        return tip;
    }

    [Fact]
    public async Task CreateAsync_AFullyFilledTip_ReadsBackEveryColumn()
    {
        var tip = await NewTipAsync();

        await _repository.CreateAsync(tip);

        FullyFilled.AssertSame(tip, (await _repository.ReadAsync(tip.Id))!);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledTipReadEarlier_SavesEveryColumn()
    {
        var created = await _repository.CreateAsync(await NewTipAsync());
        var otherSinger = await _users.CreateAsync(new KHostUser { Name = "Second tipper" });
        var edited = FullyFilled.Fill((await _repository.ReadAsync(created.Id))!, seed: 2);
        edited.UserId = otherSinger.Id;

        await _repository.UpdateAsync(edited);

        FullyFilled.AssertSame(edited, (await _repository.ReadAsync(created.Id))!);
        // The notes search reads the folded copy, which follows the edit.
        Assert.Equal(created.Id, Assert.Single((await _repository.SearchAsync(edited.Notes)).Items).Id);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledTipReadEarlier_IsRemovedAndLeavesItsSinger()
    {
        var keep = await _repository.CreateAsync(await NewTipAsync(seed: 3));
        var created = await _repository.CreateAsync(await NewTipAsync());
        var read = (await _repository.ReadAsync(created.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(created.Id));
        Assert.NotNull(await _users.ReadAsync(created.UserId));
        FullyFilled.AssertSame(keep, (await _repository.ReadAsync(keep.Id))!);
    }
}
