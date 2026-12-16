using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The header's color-blind toggle: with a host picked it is theirs, whether or not they kept
/// one before; with none, the venue's. The real venues and hosts services, over stores in memory.</summary>
public class ColorBlindLyricsToggleHostTests : BunitContext
{
    private const string Toggle = "button[aria-label='Color-blind friendly lyrics']";

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue _stored = new() { Name = "Bar 21" };
    private readonly KHostUser _mike = new() { Name = "Mike" };
    private readonly Dictionary<Guid, string> _hostRows = [];
    private readonly HostsService _hosts;

    public ColorBlindLyricsToggleHostTests()
    {
        var repository = Substitute.For<IVenuesRepository>();
        repository.ReadAsync(_stored.Id).Returns(_ => Task.FromResult<Venue?>(new Venue { Id = _stored.Id, Name = _stored.Name, Settings = _stored.Settings.Clone() }));
        repository.UpdateAsync(Arg.Any<Venue>()).Returns(call => { _stored.Settings = call.Arg<Venue>().Settings.Clone(); return Task.CompletedTask; });

        var groups = Substitute.For<IUserGroupsRepository>();
        groups.GetAllUsersInGroupAsync(HostsGroup.Id).Returns(Task.FromResult<IReadOnlyList<KHostUser>>([_mike]));
        var hostSettings = Substitute.For<IHostSettingsRepository>();
        hostSettings.ReadOverridesAsync(Arg.Any<Guid>()).Returns(call => Task.FromResult(_hostRows.GetValueOrDefault(call.Arg<Guid>())));
        hostSettings.SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<string>())
            .Returns(call => { _hostRows[call.ArgAt<Guid>(0)] = call.ArgAt<string>(1); return Task.CompletedTask; });

        _hosts = new HostsService(groups, hostSettings, Substitute.For<ICacheService>(), _broker, NullLogger<HostsService>.Instance);
        var signups = new RemoteSignups(_broker, NullLogger<RemoteSignups>.Instance);
        var venues = new VenuesService(NullLogger<VenuesService>.Instance, repository, Substitute.For<ICacheService>(), _broker, signups, _hosts);
        venues.SelectVenueAsync(_stored.Id).GetAwaiter().GetResult();

        Services.AddSingleton(Substitute.For<IFlashService>());
        Services.AddSingleton<IVenuesService>(venues);
        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddScoped<KHost.UserInterface.Services.SelectedVenueChanges>();
        Services.AddSingleton<IHostsService>(_hosts);
    }

    [Fact]
    public async Task NoHost_FlipsTheVenues()
    {
        var cut = Render<ColorBlindLyricsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        Assert.True(_stored.Settings.ColorBlindFriendlyLyrics);
    }

    [Fact]
    public async Task AHostWhoKeepsTheirOwn_FlipsTheirsAndLeavesTheVenues()
    {
        _hostRows[_mike.Id] = """{"ColorBlindFriendlyLyrics":true}""";
        await _hosts.SelectHostAsync(_mike.Id);
        var cut = Render<ColorBlindLyricsToggle>();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed")));

        await cut.Find(Toggle).ClickAsync(new());

        Assert.False((await _hosts.ReadOverridesAsync(_mike.Id))["ColorBlindFriendlyLyrics"]!.GetValue<bool>());
        Assert.False(_stored.Settings.ColorBlindFriendlyLyrics);
        Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-pressed"));
    }

    /// <summary>A host who left it to the venue makes it theirs; the venue's stays as it was.</summary>
    [Fact]
    public async Task AHostWhoLeftItToTheVenue_MakesItTheirs_AndLeavesTheVenues()
    {
        _hostRows[_mike.Id] = """{"TippingEnabled":false}""";
        await _hosts.SelectHostAsync(_mike.Id);
        var cut = Render<ColorBlindLyricsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        var theirs = await _hosts.ReadOverridesAsync(_mike.Id);
        Assert.True(theirs["ColorBlindFriendlyLyrics"]!.GetValue<bool>());
        Assert.False(theirs["TippingEnabled"]!.GetValue<bool>());
        Assert.False(_stored.Settings.ColorBlindFriendlyLyrics);
    }
}
