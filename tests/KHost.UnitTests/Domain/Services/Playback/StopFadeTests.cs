using KHost.Abstractions.Models;
using KHost.Domain.Services.Playback;

namespace KHost.UnitTests.Domain.Services.Playback;

public class StopFadeTests
{
    [Fact]
    public void Of_NoVenue_IsFiveSeconds()
        => Assert.Equal(TimeSpan.FromSeconds(5), StopFade.Of(null));

    [Fact]
    public void Of_AVenueThatNeverChose_IsFiveSeconds()
        => Assert.Equal(TimeSpan.FromSeconds(5), StopFade.Of(new Venue.VenueSettings()));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2.5, 2.5)]
    [InlineData(30, 30)]
    [InlineData(-3, 0)]
    [InlineData(5000, 600)]
    [InlineData(double.NaN, 5)]
    public void Of_AVenuesOwn_IsHeldWithinWhatIsHonoured(double saved, double expected)
        => Assert.Equal(TimeSpan.FromSeconds(expected), StopFade.Of(new Venue.VenueSettings { StopFadeSeconds = saved }));

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(2.4, 2)]
    [InlineData(7.2, 8)]
    [InlineData(45, 30)]
    [InlineData(5, 5)]
    public void NearestChoice_IsTheOfferedFadeClosest(double seconds, double expected)
        => Assert.Equal(expected, StopFade.NearestChoice(seconds));

    [Fact]
    public void Choices_OfferTheDefault()
        => Assert.Contains(StopFade.DefaultSeconds, StopFade.Choices);
}
