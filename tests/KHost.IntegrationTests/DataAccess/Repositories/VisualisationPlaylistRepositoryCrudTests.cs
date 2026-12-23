using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a background playlist with every column filled and entries
/// that fill every column of theirs, against a migrated database (which also holds the built-in
/// playlists). Each write is read back through a new context; each update and delete starts from a
/// playlist read earlier. An update goes as the Visualisations page sends it: the playlist row with
/// no entries, then its entries through <c>ReplaceEntriesAsync</c>.</summary>
[Trait("Category", "Database")]
public class VisualisationPlaylistRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-visualisations-crud");
    private readonly VisualisationPlaylistRepository _repository;

    public VisualisationPlaylistRepositoryCrudTests()
        => _repository = new VisualisationPlaylistRepository(_database, NullLogger<BaseRepository<VisualisationPlaylist>>.Instance);

    public void Dispose() => _database.Dispose();

    private static VisualisationPlaylist NewPlaylist(int seed = 1)
    {
        var playlist = FullyFilled.Fill(new VisualisationPlaylist { Name = "" }, seed);
        playlist.Entries = NewEntries(seed);
        return playlist;
    }

    private static List<VisualisationEntry> NewEntries(int seed)
        => [.. Enumerable.Range(0, 2).Select(i =>
        {
            var entry = FullyFilled.Fill(new VisualisationEntry(), seed * 10 + i);
            entry.VisualisationPlaylistId = Guid.Empty;
            entry.Position = i;
            return entry;
        })];

    private static void AssertSameEntries(IReadOnlyList<VisualisationEntry> expected, VisualisationPlaylist read)
    {
        Assert.Equal(expected.Count, read.Entries.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(read.Id, read.Entries[i].VisualisationPlaylistId);
            Assert.Equal(i, read.Entries[i].Position);
            FullyFilled.AssertSame(expected[i], read.Entries[i], "VisualisationEntry.VisualisationPlaylistId", "VisualisationEntry.Position");
        }
    }

    [Fact]
    public async Task CreateAsync_AFullyFilledPlaylistWithItsEntries_ReadsBackEveryColumn()
    {
        var playlist = NewPlaylist();

        await _repository.CreateAsync(playlist);

        var read = (await _repository.ReadWithEntriesAsync(playlist.Id))!;
        FullyFilled.AssertSame(playlist, read);
        AssertSameEntries(playlist.Entries, read);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledPlaylistReadEarlier_SavesEveryColumnAndKeepsItsEntries()
    {
        var playlist = await _repository.CreateAsync(NewPlaylist());
        var edited = FullyFilled.Fill((await _repository.ReadWithEntriesAsync(playlist.Id))!, seed: 2);
        edited.Entries = [];

        await _repository.UpdateAsync(edited);

        var read = (await _repository.ReadWithEntriesAsync(playlist.Id))!;
        FullyFilled.AssertSame(edited, read);
        AssertSameEntries(playlist.Entries, read);
        Assert.Equal(playlist.Id, Assert.Single((await _repository.SearchAsync(edited.Name)).Items).Id);
    }

    [Fact]
    public async Task ReplaceEntriesAsync_FullyFilledEntriesOnAPlaylistReadEarlier_SavesEveryColumnOfEach()
    {
        var playlist = await _repository.CreateAsync(NewPlaylist());
        var read = (await _repository.ReadWithEntriesAsync(playlist.Id))!;
        var entries = NewEntries(2);

        await _repository.ReplaceEntriesAsync(read.Id, entries);

        var after = (await _repository.ReadWithEntriesAsync(playlist.Id))!;
        AssertSameEntries(entries, after);
        FullyFilled.AssertSame(playlist, after);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledPlaylistReadEarlier_TakesItsEntriesAndLeavesTheOthers()
    {
        var keep = await _repository.CreateAsync(NewPlaylist(seed: 3));
        var playlist = await _repository.CreateAsync(NewPlaylist());
        var read = (await _repository.ReadWithEntriesAsync(playlist.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(playlist.Id));
        using var context = _database.CreateDbContext();
        Assert.False(await context.VisualisationEntries.AnyAsync(e => e.VisualisationPlaylistId == playlist.Id));
        var kept = (await _repository.ReadWithEntriesAsync(keep.Id))!;
        FullyFilled.AssertSame(keep, kept);
        AssertSameEntries(keep.Entries, kept);
    }
}
