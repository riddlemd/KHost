using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.BreakMusic;

/// <summary>The fade every provider reads: the selected venue's, kept current as it changes.</summary>
public class BreakMusicSettingsTests
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private Venue? _venue = new() { Name = "Bar" };

    public BreakMusicSettingsTests()
        => _venues.ReadSelectedVenueAsync().Returns(_ => _venue);

    [Fact]
    public void FadeDuration_AVenueThatNeverChose_IsOneAndAHalfSeconds()
        => Assert.Equal(TimeSpan.FromSeconds(1.5), new BreakMusicSettings(_venues, _broker).FadeDuration);

    [Fact]
    public void FadeDuration_IsTheSelectedVenues()
    {
        _venue!.Settings.BreakMusicFadeSeconds = 3;

        Assert.Equal(TimeSpan.FromSeconds(3), new BreakMusicSettings(_venues, _broker).FadeDuration);
    }

    /// <summary>A plugin holding the settings object sees a save, a venue switch or a host picked
    /// without being rebuilt.</summary>
    [Fact]
    public async Task FadeDuration_FollowsAVenueChangeAfterConstruction()
    {
        using var settings = new BreakMusicSettings(_venues, _broker);

        _venue!.Settings.BreakMusicFadeSeconds = 4;
        _broker.Announce(new SelectedVenueChanged());

        for (var i = 0; i < 50 && settings.FadeDuration != TimeSpan.FromSeconds(4); i++) await Task.Delay(10);
        Assert.Equal(TimeSpan.FromSeconds(4), settings.FadeDuration);
    }

    [Fact]
    public void FadeDuration_Negative_ReadsAsZero()
    {
        _venue!.Settings.BreakMusicFadeSeconds = -1;

        Assert.Equal(TimeSpan.Zero, new BreakMusicSettings(_venues, _broker).FadeDuration);
    }

    [Fact]
    public void FadeDuration_NoVenue_IsTheDefault()
    {
        _venue = null;

        Assert.Equal(TimeSpan.FromSeconds(1.5), new BreakMusicSettings(_venues, _broker).FadeDuration);
    }
}
