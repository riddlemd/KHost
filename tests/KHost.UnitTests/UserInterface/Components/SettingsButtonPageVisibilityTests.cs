using AngleSharp.Dom;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>Two pages mean anything only under a venue setting; the menu drops the irrelevant one.</summary>
public class SettingsButtonPageVisibilityTests : BunitContext
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly KHost.Abstractions.Messaging.IMessageBroker _broker;

    public SettingsButtonPageVisibilityTests()
    {
        _broker = this.AddKHostTestDefaults().Broker;

        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        Services.AddSingleton(_venues);
        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<IThemeService>());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton(Substitute.For<IHostApplicationLifetime>());
    }

    [Fact]
    public void BreakMusicManager_ShowsWhenTheVenuePlaysTheLibrarysOwnPlaylists()
    {
        ArrangeVenue(tipping: true);
        ArrangeBreakMusic(activeIsLibrary: true);

        Assert.Contains(MenuItems(), i => i.TextContent.Contains("Break Music Manager"));
    }

    /// <summary>The page follows what feeds the playlists, not who plays the audio.</summary>
    [Fact]
    public void BreakMusicManager_GoesWhenTheVenuesModeBringsItsOwnMusic()
    {
        ArrangeVenue(tipping: true);
        ArrangeBreakMusic(activeIsLibrary: false);

        Assert.DoesNotContain(MenuItems(), i => i.TextContent.Contains("Break Music Manager"));
    }

    [Fact]
    public void TipsManager_ShowsWhenTheVenueTakesTips()
    {
        ArrangeVenue(tipping: true);
        ArrangeBreakMusic(activeIsLibrary: true);

        Assert.Contains(MenuItems(), i => i.TextContent.Contains("Tips Manager"));
    }

    [Fact]
    public void TipsManager_GoesWhenTheVenueDoesNotTakeTips()
    {
        ArrangeVenue(tipping: false);
        ArrangeBreakMusic(activeIsLibrary: true);

        Assert.DoesNotContain(MenuItems(), i => i.TextContent.Contains("Tips Manager"));
    }

    /// <summary>Nothing for a tip to belong to yet.</summary>
    [Fact]
    public void NoVenueSelected_DropsBoth()
    {
        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(null));
        ArrangeBreakMusic(activeIsLibrary: true);

        var items = MenuItems();

        Assert.DoesNotContain(items, i => i.TextContent.Contains("Tips Manager"));
        // A page every venue has is still there, so this is not an empty menu passing by accident.
        Assert.Contains(items, i => i.TextContent.Contains("Users Manager"));
    }

    /// <summary>Break music switching to the library's own playlists (or away) brings the page in or
    /// out on its own; that answer is in memory, so the menu reads no venue or host for it. Break
    /// music announces every new track, pause and stop.</summary>
    [Fact]
    public async Task BreakMusicManager_FollowsABreakMusicChange_WithoutReadingVenuesOrHosts()
    {
        ArrangeVenue(tipping: true);
        ArrangeBreakMusic(activeIsLibrary: false);
        var menu = Render<SettingsButton>();
        menu.Find(".kh-dropdown__trigger").Click();
        var hosts = Services.GetRequiredService<KHost.Domain.Services.Hosts.IHostsService>();
        _venues.ClearReceivedCalls();
        hosts.ClearReceivedCalls();

        ArrangeBreakMusic(activeIsLibrary: true);
        await _broker.PublishAsync(new KHost.Abstractions.Messaging.Messages.BreakMusicChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        menu.WaitForAssertion(() => Assert.Contains(menu.FindAll(".kh-dropdown__item"), i => i.TextContent.Contains("Break Music Manager")), TimeSpan.FromSeconds(5));
        Assert.Empty(_venues.ReceivedCalls());
        await hosts.DidNotReceive().ReadHostsAsync();
    }

    private void ArrangeVenue(bool tipping)
    {
        var venue = new Venue { Name = "Test Venue" };
        venue.Settings.TippingEnabled = tipping;

        _venues.ReadSelectedVenueAsync().Returns(venue);
    }

    private void ArrangeBreakMusic(bool activeIsLibrary)
    {
        var library = Provider("Library", "LibraryBreakMusicProvider");
        var other = Provider("Jukebox", "JukeboxProvider");

        _breakMusic.LibraryProvider.Returns(library);
        _breakMusic.Providers.Returns(new List<IBreakMusicProvider> { library, other });
        _breakMusic.ActiveProvider.Returns(activeIsLibrary ? library : other);
    }

    private static IBreakMusicProvider Provider(string displayName, string sourceName)
    {
        var provider = Substitute.For<IBreakMusicProvider>();

        provider.DisplayName.Returns(displayName);
        provider.SourceName.Returns(sourceName);

        return provider;
    }

    private IReadOnlyList<IElement> MenuItems()
    {
        var menu = Render<SettingsButton>();
        menu.Find(".kh-dropdown__trigger").Click();

        return menu.FindAll(".kh-dropdown__item");
    }
}
