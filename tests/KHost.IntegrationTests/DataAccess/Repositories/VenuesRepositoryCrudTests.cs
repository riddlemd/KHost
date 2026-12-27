using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Create, update and delete of a venue whose every column, owned setting and list inside
/// its JSON settings is filled, against a migrated database. Each write is read back through a new
/// context, and each update and delete starts from a venue read earlier, as the console holds one.</summary>
[Trait("Category", "Database")]
public class VenuesRepositoryCrudTests : IDisposable
{
    private readonly MigratedSqliteDatabase _database = new("khost-venues-crud");
    private readonly VenuesRepository _repository;

    public VenuesRepositoryCrudTests()
        => _repository = new VenuesRepository(_database, NullLogger<BaseRepository<Venue>>.Instance);

    public void Dispose() => _database.Dispose();

    private static Venue NewVenue(int seed = 1) => FullyFilled.Fill(new Venue { Name = "" }, seed);

    [Fact]
    public void AFullyFilledVenue_ReachesEveryListInItsSettings()
    {
        var columns = FullyFilled.Columns<Venue>();

        Assert.Contains("Venue.Settings.ScreenLayout.Items[].Item", columns);
        Assert.Contains("Venue.Settings.LyricWordReplacements.Words[].Word", columns);
        Assert.Contains("Venue.Settings.SkipSteps.Steps[].Kind", columns);
        Assert.Contains("Venue.Settings.SkipSteps.Steps[].Places", columns);
        Assert.Contains(columns, c => c.StartsWith("Venue.Settings.QueueRotation.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateAsync_AFullyFilledVenue_ReadsBackEveryColumnAndList()
    {
        var venue = NewVenue();

        await _repository.CreateAsync(venue);

        FullyFilled.AssertSame(venue, (await _repository.ReadAsync(venue.Id))!);
    }

    [Fact]
    public async Task UpdateAsync_AFullyFilledVenueReadEarlier_SavesEveryColumnAndList()
    {
        var created = await _repository.CreateAsync(NewVenue());
        var edited = FullyFilled.Fill((await _repository.ReadAsync(created.Id))!, seed: 2);

        await _repository.UpdateAsync(edited);

        var read = (await _repository.ReadAsync(created.Id))!;
        FullyFilled.AssertSame(edited, read);
        Assert.Equal(2, read.Settings.ScreenLayout!.Items.Count);
        Assert.Equal(2, read.Settings.LyricWordReplacements!.Words.Count);
        Assert.Equal(2, read.Settings.SkipSteps!.Steps.Count);
    }

    /// <summary>Saved twice from the same read, as a second Save of an open dialog does.</summary>
    [Fact]
    public async Task UpdateAsync_AFullyFilledVenueSavedAgainUnchanged_KeepsEveryColumnAndList()
    {
        var created = await _repository.CreateAsync(NewVenue());
        var edited = FullyFilled.Fill((await _repository.ReadAsync(created.Id))!, seed: 2);
        await _repository.UpdateAsync(edited);

        await _repository.UpdateAsync((await _repository.ReadAsync(created.Id))!);

        FullyFilled.AssertSame(edited, (await _repository.ReadAsync(created.Id))!);
    }

    [Fact]
    public async Task DeleteAsync_AFullyFilledVenueReadEarlier_IsRemovedAndLeavesTheOthers()
    {
        var keep = await _repository.CreateAsync(NewVenue(seed: 3));
        var created = await _repository.CreateAsync(NewVenue());
        var read = (await _repository.ReadAsync(created.Id))!;

        Assert.True(await _repository.DeleteAsync(read.Id));

        Assert.Null(await _repository.ReadAsync(created.Id));
        FullyFilled.AssertSame(keep, (await _repository.ReadAsync(keep.Id))!);
    }
}
