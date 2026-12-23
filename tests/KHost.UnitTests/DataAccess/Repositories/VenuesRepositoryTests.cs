using KHost.Abstractions.Models;

namespace KHost.UnitTests.DataAccess.Repositories;

/// <summary>What a venue's settings do in memory; the repository against a real database is in
/// KHost.IntegrationTests (Category=Database).</summary>
public class VenuesRepositoryTests
{
    /// <summary>A copy's layout is its own: moving a component in it leaves the original alone.</summary>
    [Fact]
    public void SettingsClone_CopiesTheLayout()
    {
        var settings = new Venue.VenueSettings
        {
            ScreenLayout = new ScreenLayout { Items = [new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Bottom }] },
        };

        var clone = settings.Clone();
        clone.ScreenLayout!.Items[0].Slot = ScreenSlot.Top;

        Assert.Equal(ScreenSlot.Bottom, settings.ScreenLayout.Items[0].Slot);
    }
}
