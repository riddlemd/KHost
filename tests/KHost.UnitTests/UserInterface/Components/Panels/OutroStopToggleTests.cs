using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The break music bar's shortcut to the venue's "Stop after the last lyric": it shows the
/// setting in effect and saves the flip on the venue (or tonight's host: TonightsSettingTests).</summary>
public class OutroStopToggleTests : BunitContext
{
    private const string Toggle = "button[aria-label='Stop after the last lyric']";

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private Venue? _venue = new() { Name = "Bar 21" };

    public OutroStopToggleTests()
    {
        this.AddKHostTestDefaults(broker: _broker, flash: _flash);

        // Each read is a fresh copy, as the real service hands out.
        _venues.ReadSelectedVenueAsync().Returns(_ => Task.FromResult(_venue is null ? null : new Venue { Id = _venue.Id, Name = _venue.Name, Settings = _venue.Settings.Clone() }));
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(call => { _venue!.Settings = call.Arg<Venue>().Settings.Clone(); return Task.CompletedTask; });
        Services.AddSingleton(_venues);
    }

    [Theory]
    [InlineData(4, 7, "true", "on, 4 s — click to turn off")]
    [InlineData(null, 7, "false", "off — click to turn on (7 s)")]
    [InlineData(null, null, "false", "off — click to turn on (5 s)")]
    public void ShowsTheVenuesSetting_AndTheSecondsOnWouldUse(int? seconds, int? last, string pressed, string says)
    {
        _venue!.Settings.OutroStopSeconds = seconds;
        _venue.Settings.OutroStopLastSeconds = last;

        var button = Render<OutroStopToggle>().Find(Toggle);

        Assert.Equal(pressed, button.GetAttribute("aria-pressed"));
        Assert.Equal(seconds > 0, button.ClassList.Contains("kh-outro-stop-toggle--on"));
        Assert.EndsWith(says, button.GetAttribute("title"));
    }

    /// <summary>Music + out, the same in both states: on is the button's border and fill.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    public void TheIcon_IsANoteWithAnArrowOut(int? seconds)
    {
        _venue!.Settings.OutroStopSeconds = seconds;

        var glyph = Render<OutroStopToggle>().Find($"{Toggle} .kh-outro-stop-toggle__glyph");

        Assert.Equal(["bi-music-note-beamed", "bi-arrow-right"],
            glyph.QuerySelectorAll("i").Select(i => i.ClassList.First(c => c.StartsWith("bi-"))));
    }

    /// <summary>On brings back the seconds last used; off keeps them for next time.</summary>
    [Fact]
    public async Task Click_OffThenOn_BringsBackTheSecondsThatWereSet()
    {
        _venue!.Settings.OutroStopSeconds = 7;
        var cut = Render<OutroStopToggle>();

        await cut.Find(Toggle).ClickAsync(new());
        Assert.Null(_venue.Settings.OutroStopSeconds);
        Assert.Equal(7, _venue.Settings.OutroStopLastSeconds);
        Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-pressed"));

        await cut.Find(Toggle).ClickAsync(new());
        Assert.Equal(7, _venue.Settings.OutroStopSeconds);
        Assert.EndsWith("on, 7 s — click to turn off", cut.Find(Toggle).GetAttribute("title"));
    }

    [Fact]
    public async Task Click_OnWithNothingEverChosen_IsFiveSeconds()
    {
        var cut = Render<OutroStopToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        Assert.Equal(5, _venue!.Settings.OutroStopSeconds);
    }

    /// <summary>Edit Venue, another console or another host: the bar follows the setting in effect.</summary>
    [Fact]
    public void FollowsAChangeMadeElsewhere()
    {
        var cut = Render<OutroStopToggle>();

        _venue!.Settings.OutroStopSeconds = 3;
        _broker.Announce(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed")));
    }

    [Fact]
    public void WithNoVenue_IsGreyedOut()
    {
        _venue = null;

        var button = Render<OutroStopToggle>().Find(Toggle);

        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("Stop after the last lyric: select a venue to use it", button.GetAttribute("title"));
    }

    [Fact]
    public async Task ASaveThatFails_SaysSo()
    {
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(Task.FromException(new IOException("disk full")));
        var cut = Render<OutroStopToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        _flash.Received(1).Show("Stop after the last lyric could not be saved.", FlashType.Warning);
        Assert.False(cut.Find(Toggle).HasAttribute("disabled"));
    }
}
