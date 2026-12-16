using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The break music bar's two venue settings: "During a singer's song" as a drop-down and
/// "Singer break crossfade" as a toggle. Saving to the host or the venue is TonightsSetting's
/// (TonightsSettingTests); here a venue with no host.</summary>
public class BreakMusicBarSettingsTests : BunitContext
{
    private const string DuringTrigger = "button[aria-label=\"During a singer's song\"]";
    private const string Crossfade = "button[aria-label='Singer break crossfade']";

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private Venue? _venue = new() { Name = "Bar 21" };

    public BreakMusicBarSettingsTests()
    {
        this.AddKHostTestDefaults(broker: _broker, flash: _flash);
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Each read is a fresh copy, as the real service hands out.
        _venues.ReadSelectedVenueAsync().Returns(_ => Task.FromResult(_venue is null ? null : new Venue { Id = _venue.Id, Name = _venue.Name, Settings = _venue.Settings.Clone() }));
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(call => { _venue!.Settings = call.Arg<Venue>().Settings.Clone(); return Task.CompletedTask; });
        Services.AddSingleton(_venues);
    }

    [Theory]
    [InlineData(BreakMusicDuringSong.SameTrack, "pause-circle")]
    [InlineData(BreakMusicDuringSong.NewTrack, "skip-end-circle")]
    [InlineData(BreakMusicDuringSong.KeepPlayingSilent, "volume-mute")]
    public void DuringASingersSong_ItsIconIsTheChoiceInEffect(BreakMusicDuringSong choice, string icon)
    {
        _venue!.Settings.BreakMusicDuringSong = choice;

        var trigger = Render<BreakMusicDuringSongPicker>().Find(DuringTrigger);

        Assert.NotNull(trigger.QuerySelector($".bi-{icon}"));
        Assert.Equal($"During a singer's song: {KHost.UserInterface.Models.BreakMusicDuringSongChoices.Label(choice).ToLowerInvariant()}", trigger.GetAttribute("title"));
    }

    [Fact]
    public async Task DuringASingersSong_OpensOnTheThreeChoices_TheOneInEffectTicked()
    {
        _venue!.Settings.BreakMusicDuringSong = BreakMusicDuringSong.NewTrack;
        var cut = Render<BreakMusicDuringSongPicker>();

        await cut.Find(DuringTrigger).ClickAsync(new());

        var items = cut.FindAll(".kh-dropdown__item");
        Assert.Equal(["Stop it, then carry on with the same track", "Stop it, then play a new track", "Keep it playing, silent"],
            items.Select(item => item.TextContent.Trim()));
        Assert.Equal([false, true, false], items.Select(item => item.ClassList.Contains("kh-dropdown__item--selected")));
        Assert.NotNull(items[1].QuerySelector(".bi-check2"));
    }

    [Fact]
    public async Task DuringASingersSong_PickingAChoice_SavesIt_AndShowsIt()
    {
        var cut = Render<BreakMusicDuringSongPicker>();
        await cut.Find(DuringTrigger).ClickAsync(new());

        await cut.FindAll(".kh-dropdown__item")[2].ClickAsync(new());

        Assert.Equal(BreakMusicDuringSong.KeepPlayingSilent, _venue!.Settings.BreakMusicDuringSong);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(DuringTrigger).QuerySelector(".bi-volume-mute")));
        Assert.Empty(cut.FindAll(".kh-dropdown__item"));
    }

    /// <summary>Edit Venue, another console or another host: the bar follows the setting in effect.</summary>
    [Fact]
    public void DuringASingersSong_FollowsAChangeMadeElsewhere()
    {
        var cut = Render<BreakMusicDuringSongPicker>();

        _venue!.Settings.BreakMusicDuringSong = BreakMusicDuringSong.NewTrack;
        _broker.Announce(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(DuringTrigger).QuerySelector(".bi-skip-end-circle")));
    }

    [Fact]
    public void DuringASingersSong_WithNoVenue_IsGreyedOut()
    {
        _venue = null;

        var trigger = Render<BreakMusicDuringSongPicker>().Find(DuringTrigger);

        Assert.True(trigger.HasAttribute("disabled"));
    }

    [Fact]
    public async Task DuringASingersSong_ASaveThatFails_IsFlashed()
    {
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(Task.FromException(new IOException("disk")));
        var cut = Render<BreakMusicDuringSongPicker>();
        await cut.Find(DuringTrigger).ClickAsync(new());

        await cut.FindAll(".kh-dropdown__item")[1].ClickAsync(new());

        _flash.Received().Show(Arg.Is<string>(text => text.Contains("During a singer's song")), FlashType.Warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Crossfade_ShowsWhetherItIsOn(bool on)
    {
        _venue!.Settings.CrossfadeIntoBreakMusic = on;

        var toggle = Render<SingerBreakCrossfadeToggle>().Find(Crossfade);

        Assert.Equal(on ? "true" : "false", toggle.GetAttribute("aria-pressed"));
        Assert.Equal(on, toggle.ClassList.Contains("kh-singer-break-crossfade--on"));
        Assert.Equal($"Singer break crossfade: {(on ? "on" : "off")}", toggle.GetAttribute("title"));
        Assert.NotNull(toggle.QuerySelector("svg"));
    }

    [Fact]
    public async Task Crossfade_Click_FlipsAndSavesIt()
    {
        var cut = Render<SingerBreakCrossfadeToggle>();

        await cut.Find(Crossfade).ClickAsync(new());
        Assert.True(_venue!.Settings.CrossfadeIntoBreakMusic);
        Assert.Equal("true", cut.Find(Crossfade).GetAttribute("aria-pressed"));

        await cut.Find(Crossfade).ClickAsync(new());
        Assert.False(_venue.Settings.CrossfadeIntoBreakMusic);
    }

    /// <summary>Greyed out until its save is done, and a reading arriving meanwhile does not show
    /// over the click.</summary>
    [Fact]
    public async Task Crossfade_WhileSaving_IsGreyedOut_AndKeepsWhatWasClicked()
    {
        var hold = new TaskCompletionSource();
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(_ => hold.Task);
        var cut = Render<SingerBreakCrossfadeToggle>();

        var click = cut.Find(Crossfade).ClickAsync(new());
        cut.WaitForAssertion(() => Assert.True(cut.Find(Crossfade).HasAttribute("disabled")), TimeSpan.FromSeconds(5));

        // Edit Venue meanwhile turns it on and announces it.
        _venue!.Settings.CrossfadeIntoBreakMusic = true;
        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        await Services.GetRequiredService<KHost.UserInterface.Services.SelectedVenueChanges>().LastRefresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("false", cut.Find(Crossfade).GetAttribute("aria-pressed"));

        hold.SetResult();
        await click.WaitAsync(TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() => Assert.False(cut.Find(Crossfade).HasAttribute("disabled")), TimeSpan.FromSeconds(5));
        Assert.Equal("true", cut.Find(Crossfade).GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Crossfade_FollowsAChangeMadeElsewhere()
    {
        var cut = Render<SingerBreakCrossfadeToggle>();

        _venue!.Settings.CrossfadeIntoBreakMusic = true;
        _broker.Announce(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Crossfade).GetAttribute("aria-pressed")));
    }

    [Fact]
    public void Crossfade_WithNoVenue_IsGreyedOut()
    {
        _venue = null;

        Assert.True(Render<SingerBreakCrossfadeToggle>().Find(Crossfade).HasAttribute("disabled"));
    }

    [Fact]
    public async Task Crossfade_ASaveThatFails_IsFlashed_AndStaysAsItWas()
    {
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(Task.FromException(new IOException("disk")));
        var cut = Render<SingerBreakCrossfadeToggle>();

        await cut.Find(Crossfade).ClickAsync(new());

        _flash.Received().Show(Arg.Is<string>(text => text.Contains("Singer break crossfade")), FlashType.Warning);
        Assert.Equal("false", cut.Find(Crossfade).GetAttribute("aria-pressed"));
    }

    /// <summary>With a host picked the bar's change is theirs: the venue row is never written.</summary>
    [Fact]
    public async Task Crossfade_WithAHostPicked_SavesToTheHost()
    {
        var hosts = Services.GetRequiredService<IHostsService>();
        var mike = Guid.NewGuid();
        hosts.Selected.Returns(new HostSelection(mike, "Mike", []));
        hosts.ReadOverridesAsync(mike).Returns(Task.FromResult(new System.Text.Json.Nodes.JsonObject()));
        var cut = Render<SingerBreakCrossfadeToggle>();

        await cut.Find(Crossfade).ClickAsync(new());

        await hosts.Received().SaveOverridesAsync(mike, Arg.Is<System.Text.Json.Nodes.JsonObject>(own => own["CrossfadeIntoBreakMusic"]!.GetValue<bool>()));
        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
    }
}
