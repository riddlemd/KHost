using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The header's shortcut to the venue's color-blind friendly lyrics: it shows what is in
/// effect and saves what it shows, through the selected venue.</summary>
public class ColorBlindLyricsToggleTests : BunitContext
{
    private const string Toggle = "button[aria-label='Color-blind friendly lyrics']";

    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private Venue? _stored = new() { Name = "Bar 21" };

    public ColorBlindLyricsToggleTests()
    {
        // A fresh copy per read, as the real service reads one, so a click cannot edit the stored one.
        _venues.ReadSelectedVenueAsync().Returns(_ => _stored is null
            ? null
            : new Venue { Id = _stored.Id, Name = _stored.Name, Settings = _stored.Settings.Clone() });

        Services.AddSingleton(_venues);
        Services.AddSingleton(_flash);
        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddScoped<KHost.UserInterface.Services.SelectedVenueChanges>();
        // No host picked: a save goes to the venue.
        Services.AddSingleton(Substitute.For<KHost.Domain.Services.Hosts.IHostsService>());
    }

    [Theory]
    [InlineData(true, "true", "bi-palette-fill", "on — click to turn off")]
    [InlineData(false, "false", "bi-palette", "off — click to turn on")]
    public void Render_ShowsTheVenuesSetting(bool on, string pressed, string icon, string says)
    {
        _stored!.Settings.ColorBlindFriendlyLyrics = on;

        var cut = Render<ColorBlindLyricsToggle>();
        var button = cut.Find(Toggle);

        Assert.Equal(pressed, button.GetAttribute("aria-pressed"));
        Assert.Equal(on, button.ClassList.Contains("kh-header-toggle--on"));
        Assert.Contains(icon, button.QuerySelector("i")!.ClassList);
        Assert.EndsWith(says, button.GetAttribute("title"));
        Assert.False(button.HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Click_SavesTheFlippedValueOnTheVenue_AndShowsIt(bool on)
    {
        _stored!.Settings.ColorBlindFriendlyLyrics = on;
        var cut = Render<ColorBlindLyricsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        await _venues.Received(1).UpdateAsync(Arg.Is<Venue>(v => v.Settings.ColorBlindFriendlyLyrics == !on));
        Assert.Equal((!on).ToString().ToLowerInvariant(), cut.Find(Toggle).GetAttribute("aria-pressed"));
    }

    /// <summary>Read again at the click rather than kept from the render, so an edit made since (in
    /// Edit Venue, say) is not saved back over.</summary>
    [Fact]
    public async Task Click_SavesTheVenueAsItIsNow_ChangingOnlyThisSetting()
    {
        var cut = Render<ColorBlindLyricsToggle>();
        _stored!.Settings.MarqueeMessage = "Two for one";

        await cut.Find(Toggle).ClickAsync(new());

        await _venues.Received(1).UpdateAsync(Arg.Is<Venue>(v => v.Settings.ColorBlindFriendlyLyrics && v.Settings.MarqueeMessage == "Two for one"));
    }

    [Fact]
    public async Task Click_TheSaveFails_StaysAsSaved_AndSaysSo()
    {
        _venues.UpdateAsync(Arg.Any<Venue>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<ColorBlindLyricsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-pressed"));
        _flash.Received(1).Show("Color-blind friendly lyrics could not be saved.", FlashType.Warning);
    }

    /// <summary>With no venue there is nowhere to keep it: the button stays, greyed out, saying why.</summary>
    [Fact]
    public async Task NoVenueSelected_TheButtonIsGreyedOut_AndSaysWhy()
    {
        _stored = null;

        var cut = Render<ColorBlindLyricsToggle>();
        var button = cut.Find(Toggle);

        Assert.True(button.HasAttribute("disabled"));
        Assert.Contains("venue", button.GetAttribute("title"));
        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
    }

    /// <summary>Edit Venue, another console or a host switch changed it: this one follows.</summary>
    [Fact]
    public void TheWordsChange_ReadsTheVenueAgain()
    {
        var cut = Render<ColorBlindLyricsToggle>();

        _stored!.Settings.ColorBlindFriendlyLyrics = true;
        _broker.Announce(new TimedLyricsSettingsChanged());

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed")));
    }

    [Fact]
    public void AnotherVenueSelected_ReadsItsSetting()
    {
        var cut = Render<ColorBlindLyricsToggle>();

        _stored = new Venue { Name = "Club", Settings = { ColorBlindFriendlyLyrics = true } };
        _broker.Announce(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed")));
    }
}
