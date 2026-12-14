using KHost.Abstractions.Models;
using KHost.Domain.Services.BreakMusic;

namespace KHost.UnitTests.Domain.Services.BreakMusic;

public class BreakMusicFadeTests
{
    [Theory]
    [InlineData(null, 1.5)]
    [InlineData(3.0, 3)]
    [InlineData(-2.0, 0)]
    [InlineData(600.0, 60)]
    public void Of_IsTheVenuesHeldToWhatIsHonoured(double? stored, double seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), BreakMusicFade.Of(new Venue.VenueSettings { BreakMusicFadeSeconds = stored }));

    [Fact]
    public void Of_NoVenue_IsTheDefault()
        => Assert.Equal(TimeSpan.FromSeconds(1.5), BreakMusicFade.Of(null));

    [Fact]
    public void Choices_AreTheOnesAppSettingsOffered()
        => Assert.Equal([0, 0.5, 1, 1.5, 2, 3, 4, 5], BreakMusicFade.Choices);
}
