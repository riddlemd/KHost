using KHost.Abstractions.Models;
using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The venue's "Lead-in after a pause of": its default, the range honoured, and what is stored.</summary>
public class LeadInPauseTests
{
    /// <summary>A venue that never chose, or none selected, waits three seconds.</summary>
    [Fact]
    public void Of_NothingChosen_IsThreeSeconds()
    {
        Assert.Equal(3, LeadInPause.Of(new Venue.VenueSettings()));
        Assert.Equal(3, LeadInPause.Of(null));
    }

    /// <summary>A hand-edited value is held to the choices, so it never puts a marker on every line or on none.</summary>
    [Theory]
    [InlineData(4, 4)]
    [InlineData(0, 1)]
    [InlineData(30, 5)]
    public void Of_HoldsTheVenuesPauseToTheChoices(int stored, int expected)
        => Assert.Equal(expected, LeadInPause.Of(new Venue.VenueSettings { DynamicLeadInPauseSeconds = stored }));

    /// <summary>Only read while lead-ins are on: off (or no venue) adds none at any pause.</summary>
    [Theory]
    [InlineData(true, 2, 2)]
    [InlineData(false, 2, null)]
    public void WhenOn_IsThePauseOnlyWhileLeadInsAreOn(bool on, int stored, int? expected)
        => Assert.Equal(expected, LeadInPause.WhenOn(new Venue.VenueSettings { DynamicLeadIns = on, DynamicLeadInPauseSeconds = stored }));

    [Fact]
    public void WhenOn_NoVenue_IsNone()
        => Assert.Null(LeadInPause.WhenOn(null));

    /// <summary>The default is stored as unset, so an untouched venue keeps following it.</summary>
    [Theory]
    [InlineData(3, null)]
    [InlineData(2, 2)]
    [InlineData(9, 5)]
    public void Set_StoresTheDefaultAsUnset(int chosen, int? stored)
    {
        var settings = new Venue.VenueSettings { DynamicLeadInPauseSeconds = 4 };

        LeadInPause.Set(settings, chosen);

        Assert.Equal(stored, settings.DynamicLeadInPauseSeconds);
    }
}
