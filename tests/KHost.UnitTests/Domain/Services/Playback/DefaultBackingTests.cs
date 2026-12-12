using KHost.Abstractions.Models;
using KHost.Domain.Services.Playback;

namespace KHost.UnitTests.Domain.Services.Playback;

public class DefaultBackingTests
{
    [Fact]
    public void Of_NoVenue_IsFull()
        => Assert.Equal(100, DefaultBacking.Of(null));

    [Fact]
    public void Of_AVenueThatNeverChose_IsFull()
        => Assert.Equal(100, DefaultBacking.Of(new Venue.VenueSettings()));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(60, 60)]
    [InlineData(140, 100)]
    [InlineData(-5, 0)]
    public void Of_AVenuesOwn_IsHeldToAFadersRange(int saved, int expected)
        => Assert.Equal(expected, DefaultBacking.Of(new Venue.VenueSettings { DefaultBackingVolume = saved }));
}
