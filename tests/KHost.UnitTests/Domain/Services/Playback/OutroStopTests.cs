using KHost.Abstractions.Models;
using KHost.Domain.Services.Playback;

namespace KHost.UnitTests.Domain.Services.Playback;

/// <summary>The venue's "Stop after the last lyric": read, set and toggled.</summary>
public class OutroStopTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData(4, 4)]
    [InlineData(25, 10)]
    [InlineData(-3, 0)]
    public void Of_IsOff_ByDefault_AndHeldToTheChoices(int? stored, int expected)
        => Assert.Equal(expected, OutroStop.Of(new Venue.VenueSettings { OutroStopSeconds = stored }));

    [Fact]
    public void Of_NoVenue_IsOff()
        => Assert.Equal(0, OutroStop.Of(null));

    /// <summary>Never Off, so turning it on always turns it on.</summary>
    [Theory]
    [InlineData(null, 5)]
    [InlineData(0, 1)]
    [InlineData(99, 10)]
    [InlineData(7, 7)]
    public void LastOf_IsOneOfTheOnChoices(int? stored, int expected)
        => Assert.Equal(expected, OutroStop.LastOf(new Venue.VenueSettings { OutroStopLastSeconds = stored }));

    [Fact]
    public void Choices_AreOffThenEachSecondToTen()
        => Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10], OutroStop.Choices);

    [Fact]
    public void Turn_OnWithNothingChosen_IsFiveSeconds_StoredAsTheDefault()
    {
        var settings = new Venue.VenueSettings();

        OutroStop.Turn(settings, on: true);

        Assert.Equal(5, settings.OutroStopSeconds);
        Assert.Null(settings.OutroStopLastSeconds);
    }

    [Fact]
    public void Turn_OffThenOn_BringsBackTheSecondsThatWereSet()
    {
        var settings = new Venue.VenueSettings { OutroStopSeconds = 7 };

        OutroStop.Turn(settings, on: false);
        Assert.Null(settings.OutroStopSeconds);
        Assert.Equal(7, settings.OutroStopLastSeconds);

        OutroStop.Turn(settings, on: true);
        Assert.Equal(7, settings.OutroStopSeconds);
    }

    [Fact]
    public void Set_Zero_IsOff_AndKeepsTheLastSeconds()
    {
        var settings = new Venue.VenueSettings { OutroStopSeconds = 3, OutroStopLastSeconds = 3 };

        OutroStop.Set(settings, 0);

        Assert.Null(settings.OutroStopSeconds);
        Assert.Equal(3, settings.OutroStopLastSeconds);
    }
}
