using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Deleting a venue against the real schema. A venue's settings are stored as JSON holding
/// lists (the screen layout's components, the lyric word filter), which a delete of an untracked row
/// cannot remove: the console showed its error bar and the venue stayed.</summary>
[Trait("Category", "Database")]
public class VenuesRepositoryDeleteTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private readonly VenuesRepository _repository;

    public VenuesRepositoryDeleteTests()
        => _repository = new VenuesRepository(_database, NullLogger<BaseRepository<Venue>>.Instance);

    [Fact]
    public async Task DeleteAsync_AVenueWithAScreenLayoutAndAWordFilter_IsRemoved()
    {
        var keep = await _repository.CreateAsync(new Venue { Name = "The Annex" });
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings
            {
                ScreenLayout = new ScreenLayout
                {
                    Items =
                    [
                        new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Top, Order = 0 },
                        new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Bottom, Order = 0 },
                    ],
                },
                LyricWordReplacements = new LyricWordReplacements
                {
                    Words = [new() { Word = "damn", Replacement = "darn" }],
                },
                SkipSteps = new SkipSteps
                {
                    Steps = [new() { Kind = SkipStepKind.Places, Places = 2 }, new() { Kind = SkipStepKind.Remove }],
                },
            },
        });

        Assert.True(await _repository.DeleteAsync(venue.Id));

        Assert.Null(await _repository.ReadAsync(venue.Id));
        Assert.NotNull(await _repository.ReadAsync(keep.Id));
    }

    /// <summary>The Venues Manager reads the list, then deletes from it: the row it names was
    /// read by an earlier context, and saved since.</summary>
    [Fact]
    public async Task DeleteAsync_AVenueSavedAfterItWasRead_IsRemoved()
    {
        var venue = await _repository.CreateAsync(new Venue { Name = "The Alley" });
        var edited = (await _repository.ReadAsync(venue.Id))!;
        edited.Settings.ScreenLayout = new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.LyricProgress, Slot = ScreenSlot.Bottom, Order = 0 }],
        };
        await _repository.UpdateAsync(edited);

        Assert.True(await _repository.DeleteAsync(venue.Id));

        Assert.Null(await _repository.ReadAsync(venue.Id));
    }

    [Fact]
    public async Task DeleteAsync_AVenueWithDefaultSettings_IsRemoved()
    {
        var venue = await _repository.CreateAsync(new Venue { Name = "The Alley" });

        Assert.True(await _repository.DeleteAsync(venue.Id));

        Assert.Null(await _repository.ReadAsync(venue.Id));
    }

    [Fact]
    public async Task DeleteAsync_AVenueThatIsNotThere_SaysSo()
        => Assert.False(await _repository.DeleteAsync(Guid.NewGuid()));

    public void Dispose() => _database.Dispose();
}
