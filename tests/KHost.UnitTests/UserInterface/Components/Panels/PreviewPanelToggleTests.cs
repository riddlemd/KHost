using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The Now Playing header's Preview panel button: the venue's "Show the Preview panel", one
/// click from the song, saved through the selected venue.</summary>
public class PreviewPanelToggleTests : BunitContext
{
    private const string Toggle = "button[aria-label='Preview panel']";

    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private Venue? _stored = new() { Name = "Bar 21" };

    public PreviewPanelToggleTests()
    {
        // A fresh copy per read, as the real service reads one, so a click cannot edit the stored one.
        _venues.ReadSelectedVenueAsync().Returns(_ => _stored is null
            ? null
            : new Venue { Id = _stored.Id, Name = _stored.Name, Settings = _stored.Settings.Clone() });

        Services.AddSingleton(_venues);
        Services.AddSingleton(_flash);
        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddScoped<SelectedVenueChanges>();
        // No host picked: a save goes to the venue.
        Services.AddSingleton(Substitute.For<KHost.Domain.Services.Hosts.IHostsService>());
    }

    [Theory]
    [InlineData(true, "true", "bi-display-fill", "on — click to turn off")]
    [InlineData(false, "false", "bi-display", "off — click to turn on")]
    public void Render_ShowsTheVenuesSetting(bool on, string pressed, string icon, string says)
    {
        // Given a venue with the panel on or off
        _stored!.Settings.ShowPreviewPanel = on;

        // When the button renders
        var button = Render<PreviewPanelToggle>().Find(Toggle);

        // Then it shows that state
        Assert.Equal(pressed, button.GetAttribute("aria-pressed"));
        Assert.Equal(on, button.ClassList.Contains("kh-header-toggle--on"));
        Assert.Contains(icon, button.QuerySelector("i")!.ClassList);
        Assert.EndsWith(says, button.GetAttribute("title"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Click_SavesTheFlippedValueOnTheVenue_AndShowsIt(bool on)
    {
        // Given the button showing the venue's setting
        _stored!.Settings.ShowPreviewPanel = on;
        var cut = Render<PreviewPanelToggle>();

        // When it is clicked
        await cut.Find(Toggle).ClickAsync(new());

        // Then the venue is saved flipped, and the button says so
        await _venues.Received(1).UpdateAsync(Arg.Is<Venue>(v => v.Settings.ShowPreviewPanel == !on));
        Assert.Equal((!on).ToString().ToLowerInvariant(), cut.Find(Toggle).GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task Click_TheSaveFails_StaysAsSaved_AndSaysSo()
    {
        // Given a save that fails
        _venues.UpdateAsync(Arg.Any<Venue>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<PreviewPanelToggle>();

        // When the button is clicked
        await cut.Find(Toggle).ClickAsync(new());

        // Then it still shows on, and a flash says it wasn't kept
        Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed"));
        _flash.Received(1).Show("The Preview panel could not be saved.", FlashType.Warning);
    }

    [Fact]
    public void NoVenueSelected_TheButtonIsGrayedOut_AndSaysWhy()
    {
        // Given no venue selected
        _stored = null;

        // When the button renders
        var button = Render<PreviewPanelToggle>().Find(Toggle);

        // Then it is disabled and says to pick a venue
        Assert.True(button.HasAttribute("disabled"));
        Assert.Contains("select a venue", button.GetAttribute("title"));
    }

    /// <summary>Edit Venue, another console or a host switch changed it: this one follows.</summary>
    [Fact]
    public void TheVenueChanges_ReadsItAgain()
    {
        // Given the button showing on
        var cut = Render<PreviewPanelToggle>();

        // When the venue is saved with the panel off
        _stored!.Settings.ShowPreviewPanel = false;
        _broker.Announce(new SelectedVenueChanged());

        // Then the button shows off
        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-pressed")));
    }
}
