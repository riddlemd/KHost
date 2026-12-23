using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a performance with every column filled (each voice's level,
/// a background with all its options, every nullable set), against a migrated database. Each write
/// is read back through a new context; each update and delete starts from a row read earlier.</summary>
[Trait("Category", "Database")]
public class PerformancesRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-performances-crud");
    private readonly PerformancesRepository _repository;

    public PerformancesRepositoryCrudTests()
        => _repository = new PerformancesRepository(_database, NullLogger<BaseRepository<Performance>>.Instance);

    public void Dispose() => _database.Dispose();

    private static Performance NewPerformance(int seed = 1) => FullyFilled.Fill(new Performance(), seed);

    [Fact]
    public async Task CreateAsync_AFullyFilledPerformance_ReadsBackEveryColumn()
    {
        var performance = NewPerformance();

        await _repository.CreateAsync(performance);

        var read = (await _repository.ReadAsync(performance.Id))!;
        FullyFilled.AssertSame(performance, read);
        Assert.Equal(2, read.VoiceVolumes!.Count);
        Assert.NotNull(read.Background);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledPerformanceReadEarlier_SavesEveryColumn()
    {
        var created = await _repository.CreateAsync(NewPerformance());
        var edited = FullyFilled.Fill((await _repository.ReadAsync(created.Id))!, seed: 2);

        await _repository.UpdateAsync(edited);

        FullyFilled.AssertSame(edited, (await _repository.ReadAsync(created.Id))!);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledPerformanceReadEarlier_IsRemovedAndLeavesTheOthers()
    {
        var keep = await _repository.CreateAsync(NewPerformance(seed: 3));
        var created = await _repository.CreateAsync(NewPerformance());
        var read = (await _repository.ReadAsync(created.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(created.Id));
        FullyFilled.AssertSame(keep, (await _repository.ReadAsync(keep.Id))!);
    }
}
