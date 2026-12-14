using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services;

/// <summary>A dashboard shortcut saves to tonight's host when one is picked, even a setting they
/// have not kept before, and to the venue when none is. The real venues and hosts services, over
/// stores in memory.</summary>
public class TonightsSettingTests
{
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue _stored = new() { Name = "Bar 21" };
    private readonly KHostUser _mike = new() { Name = "Mike" };
    private readonly Dictionary<Guid, string> _hostRows = [];
    private readonly HostsService _hosts;
    private readonly VenuesService _venues;
    private readonly IVenuesRepository _repository = Substitute.For<IVenuesRepository>();

    public TonightsSettingTests()
    {
        var repository = _repository;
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
        _venues = new VenuesService(NullLogger<VenuesService>.Instance, repository, Substitute.For<ICacheService>(), _broker, signups, _hosts);
        _venues.SelectVenueAsync(_stored.Id).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task NoHost_SavesToTheVenue()
    {
        var saved = await TonightsSetting.SaveAsync(_venues, _hosts, s => s.CrossfadeIntoBreakMusic = true);

        Assert.True(saved);
        Assert.True(_stored.Settings.CrossfadeIntoBreakMusic);
    }

    /// <summary>Unlike Edit Venue's shortcuts that follow whoever already keeps the setting, the bar's
    /// change is the host's own from the first click: the venue is left as it was.</summary>
    [Fact]
    public async Task AHostWhoNeverKeptIt_GetsItAsTheirOwn_AndTheVenueIsUntouched()
    {
        _hostRows[_mike.Id] = """{"TippingEnabled":false}""";
        await _hosts.SelectHostAsync(_mike.Id);

        await TonightsSetting.SaveAsync(_venues, _hosts, s => s.BreakMusicDuringSong = BreakMusicDuringSong.NewTrack);

        var own = await _hosts.ReadOverridesAsync(_mike.Id);
        Assert.Equal((int)BreakMusicDuringSong.NewTrack, own["BreakMusicDuringSong"]!.GetValue<int>());
        Assert.False(own["TippingEnabled"]!.GetValue<bool>());
        Assert.Equal(BreakMusicDuringSong.SameTrack, _stored.Settings.BreakMusicDuringSong);
        Assert.Equal(BreakMusicDuringSong.NewTrack, (await _venues.ReadSelectedVenueAsync())!.Settings.BreakMusicDuringSong);
    }

    [Fact]
    public async Task AHostWhoKeepsIt_HasTheirsChanged()
    {
        _hostRows[_mike.Id] = """{"CrossfadeIntoBreakMusic":true}""";
        await _hosts.SelectHostAsync(_mike.Id);

        await TonightsSetting.SaveAsync(_venues, _hosts, s => s.CrossfadeIntoBreakMusic = false);

        Assert.False((await _hosts.ReadOverridesAsync(_mike.Id))["CrossfadeIntoBreakMusic"]!.GetValue<bool>());
        Assert.False(_stored.Settings.CrossfadeIntoBreakMusic);
    }

    /// <summary>Clicking what is already in effect stores nothing: no row for the host, no save.</summary>
    [Fact]
    public async Task NothingChanged_StoresNothing()
    {
        await _hosts.SelectHostAsync(_mike.Id);

        Assert.True(await TonightsSetting.SaveAsync(_venues, _hosts, s => s.CrossfadeIntoBreakMusic = false));

        Assert.False(_hostRows.ContainsKey(_mike.Id));
    }

    [Fact]
    public async Task NoHost_NothingChanged_LeavesTheVenueUnwritten()
    {
        Assert.True(await TonightsSetting.SaveAsync(_venues, _hosts, s => s.CrossfadeIntoBreakMusic = false));

        await _repository.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
    }

    [Fact]
    public async Task NoVenue_SavesNothing()
    {
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(null));

        Assert.False(await TonightsSetting.SaveAsync(venues, _hosts, s => s.CrossfadeIntoBreakMusic = true));
        await venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
    }
}
