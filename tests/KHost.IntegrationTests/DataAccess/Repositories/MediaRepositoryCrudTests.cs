using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a library row with every column filled, against a migrated
/// database; each write read back through a new context, each update and delete starting from a
/// row read earlier.</summary>
[Trait("Category", "Database")]
public class MediaRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-media-crud");
    private readonly MediaRepository _repository;

    public MediaRepositoryCrudTests()
        => _repository = new MediaRepository(_database, NullLogger<BaseRepository<Media>>.Instance);

    public void Dispose() => _database.Dispose();

    private static Media NewMedia(int seed = 1) => FullyFilled.Fill(new Media { FilePath = "", Title = "" }, seed);

    [Fact]
    public async Task CreateAsync_AFullyFilledRow_ReadsBackEveryColumn()
    {
        var media = NewMedia();

        await _repository.CreateAsync(media);

        FullyFilled.AssertSame(media, (await _repository.ReadAsync(media.Id))!);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledRowReadEarlier_SavesEveryColumn()
    {
        var created = await _repository.CreateAsync(NewMedia());
        var edited = FullyFilled.Fill((await _repository.ReadAsync(created.Id))!, seed: 2);

        await _repository.UpdateAsync(edited);

        FullyFilled.AssertSame(edited, (await _repository.ReadAsync(created.Id))!);
        // The search columns follow the edit, as the library's search reads them.
        var found = await _repository.SearchAsync(edited.Title, 1, 10, sort: null, MediaSearchOptions.AllTypes);
        Assert.Equal(created.Id, Assert.Single(found.Items).Id);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledRowReadEarlier_IsRemovedAndLeavesTheOthers()
    {
        var keep = await _repository.CreateAsync(NewMedia(seed: 3));
        var created = await _repository.CreateAsync(NewMedia());
        var read = (await _repository.ReadAsync(created.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(created.Id));
        FullyFilled.AssertSame(keep, (await _repository.ReadAsync(keep.Id))!);
    }
}
