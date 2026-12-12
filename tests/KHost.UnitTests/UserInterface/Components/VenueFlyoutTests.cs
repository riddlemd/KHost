using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The menu's venue switcher hands Edit Venue the venue's own settings, never the copy the
/// menu holds with tonight's host's settings on it.</summary>
public class VenueFlyoutTests : BunitContext
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();

    public VenueFlyoutTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs);
        Services.AddSingleton(_venues);
    }

    [Fact]
    public async Task EditVenue_OpensOnTheVenueAsStored()
    {
        var stored = new Venue { Name = "Bar 21", Settings = { LyricsOffsetMilliseconds = 40 } };
        var inEffect = new Venue { Id = stored.Id, Name = "Bar 21", Settings = { LyricsOffsetMilliseconds = -80 } };
        _venues.ReadAsync(stored.Id).Returns(stored);

        var cut = Render<VenueFlyout>(ps => ps.Add(p => p.Venues, [inEffect]).Add(p => p.SelectedVenue, inEffect));
        await cut.FindAll(".kh-dropdown__item").Single(b => b.TextContent.Contains("Edit venue")).ClickAsync(new());

        await _dialogs.Received(1).RequestEditAsync(
            Arg.Is<Venue?>(v => v != null && v.Settings.LyricsOffsetMilliseconds == 40),
            Arg.Any<Func<Venue?, Task>>(), Arg.Any<Action?>(), Arg.Any<Action?>());
    }
}
