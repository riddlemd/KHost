using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The host picker beside the venue in the menu's Quick Settings: who is hosting tonight,
/// and the pick itself.</summary>
public class SettingsButtonHostTests : BunitContext
{
    private readonly IHostsService _hosts = Substitute.For<IHostsService>();
    private readonly KHostUser _mike = new() { Name = "Mike" };
    private readonly KHostUser _anna = new() { Name = "Anna" };
    private readonly KHostTestServices _defaults;

    public SettingsButtonHostTests()
    {
        _defaults = this.AddKHostTestDefaults();

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());

        // As the service hands them out: by name.
        _hosts.ReadHostsAsync().Returns(Task.FromResult<IReadOnlyList<KHostUser>>([_anna, _mike]));

        Services.AddSingleton(venues);
        Services.AddSingleton(Substitute.For<IThemeService>());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton(Substitute.For<IHostApplicationLifetime>());
        Services.AddSingleton(Substitute.For<IBreakMusicService>());
        Services.AddSingleton(_hosts);
    }

    [Fact]
    public void NoHost_TheRowSaysNone()
        => Assert.Equal("None", HostRow(Open()).QuerySelector(".kh-settings-menu__value")!.TextContent.Trim());

    /// <summary>Whose night it is, and nothing more: a count of their own settings beside the name
    /// read as clutter in a row of plain names.</summary>
    [Fact]
    public void AHostWithTheirOwnSettings_TheRowNamesThemAlone()
    {
        _hosts.Selected.Returns(new HostSelection(_mike.Id, "Mike",
            new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false, ["MarqueeMessage"] = "Mine" }));

        Assert.Equal("Mike", HostRow(Open()).QuerySelector(".kh-settings-menu__value")!.TextContent.Trim());
    }

    [Fact]
    public void AHostWithNoneOfTheirOwn_TheRowNamesThem()
    {
        _hosts.Selected.Returns(new HostSelection(_mike.Id, "Mike", []));

        Assert.Equal("Mike", HostRow(Open()).QuerySelector(".kh-settings-menu__value")!.TextContent.Trim());
    }

    [Fact]
    public void ThePicker_OffersNoHostThenEveryHostByName()
    {
        var cut = Open();

        HostRow(cut).Click();

        Assert.Equal(["No host", "Anna", "Mike"],
            cut.FindAll(".kh-settings-menu__flyout .kh-dropdown__item").Select(i => i.TextContent.Trim()));
    }

    [Fact]
    public void ThePicker_ChecksTheHostInEffect()
    {
        _hosts.Selected.Returns(new HostSelection(_mike.Id, "Mike", []));
        var cut = Open();

        HostRow(cut).Click();

        var selected = cut.Find(".kh-settings-menu__flyout .kh-dropdown__item--selected");
        Assert.Equal("Mike", selected.TextContent.Trim());
    }

    [Fact]
    public async Task PickingAHost_SelectsThem()
    {
        var cut = Open();
        HostRow(cut).Click();

        cut.FindAll(".kh-settings-menu__flyout .kh-dropdown__item").Single(i => i.TextContent.Trim() == "Mike").Click();

        await _hosts.Received(1).SelectHostAsync(_mike.Id);
    }

    [Fact]
    public async Task PickingNoHost_ClearsThePick()
    {
        _hosts.Selected.Returns(new HostSelection(_mike.Id, "Mike", []));
        var cut = Open();
        HostRow(cut).Click();

        cut.FindAll(".kh-settings-menu__flyout .kh-dropdown__item").Single(i => i.TextContent.Trim() == "No host").Click();

        await _hosts.Received(1).SelectHostAsync(null);
    }

    [Fact]
    public void NobodyInTheHostsGroup_SaysSo()
    {
        _hosts.ReadHostsAsync().Returns(Task.FromResult<IReadOnlyList<KHostUser>>([]));
        var cut = Open();

        HostRow(cut).Click();

        var none = cut.FindAll(".kh-settings-menu__flyout .kh-dropdown__item").Last();
        Assert.Equal("No hosts yet", none.TextContent.Trim());
        Assert.True(none.HasAttribute("disabled"));
    }

    /// <summary>A pick made elsewhere (or a host's settings saved) shows in the row at once.</summary>
    [Fact]
    public void TheHostChanging_RedrawsTheRow()
    {
        var cut = Open();
        _hosts.Selected.Returns(new HostSelection(_mike.Id, "Mike", new JsonObject { ["TippingEnabled"] = false }));

        _defaults.Broker.Announce(new SelectedHostChanged());

        cut.WaitForAssertion(() => Assert.Equal("Mike", HostRow(cut).QuerySelector(".kh-settings-menu__value")!.TextContent.Trim()));
    }

    private IRenderedComponent<SettingsButton> Open()
    {
        var menu = Render<SettingsButton>();
        menu.Find(".kh-dropdown__trigger").Click();
        return menu;
    }

    private static IElement HostRow(IRenderedComponent<SettingsButton> cut)
        => cut.FindAll(".kh-dropdown__item").Single(i => i.ChildNodes
            .Where(n => n.NodeType == NodeType.Text).Any(n => n.TextContent.Trim() == "Host"));
}
