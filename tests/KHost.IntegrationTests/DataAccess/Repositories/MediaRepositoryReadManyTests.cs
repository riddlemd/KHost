using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

[Trait("Category", "Database")]
public class MediaRepositoryReadManyTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private readonly MediaRepository _repository;

    public MediaRepositoryReadManyTests()
        => _repository = new MediaRepository(_database, NullLogger<BaseRepository<Media>>.Instance);

    [Fact]
    public async Task ReadManyAsync_ReturnsTheRowsAskedFor_EachOnce_AndLeavesOutUnknownIds()
    {
        var africa = MakeMedia("/music/africa.mp4");
        var rosanna = MakeMedia("/music/rosanna.mp4");
        var hold = MakeMedia("/music/hold-the-line.mp4");
        await _database.SeedAsync(africa, rosanna, hold);

        var rows = await _repository.ReadManyAsync([africa.Id, rosanna.Id, africa.Id, Guid.NewGuid()]);

        Assert.Equal(
            new[] { africa.Id, rosanna.Id }.Order(),
            rows.Select(r => r.Id).Order());
    }

    [Fact]
    public async Task ReadManyAsync_WithNoIds_ReturnsNothing()
    {
        await _database.SeedAsync(MakeMedia("/music/africa.mp4"));

        Assert.Empty(await _repository.ReadManyAsync([]));
    }

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private static Media MakeMedia(string filePath) => new()
    {
        Id = Guid.NewGuid(),
        Title = Path.GetFileNameWithoutExtension(filePath),
        Artist = "Toto",
        FilePath = filePath,
        Format = "mp4",
        Status = MediaStatus.Ready,
    };
}
