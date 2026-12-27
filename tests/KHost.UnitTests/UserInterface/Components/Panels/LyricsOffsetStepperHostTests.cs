using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The header's lyrics offset changes whatever is in effect: tonight's host's own offset
/// when they keep one, else the venue's. The real venues and hosts services, over stores in memory.</summary>
public class LyricsOffsetStepperHostTests : BunitContext
{
    private const string Later = ".kh-lyrics-offset__later";
    private const string Value = ".kh-lyrics-offset__value";

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue _stored = new() { Name = "Bar 21", Settings = { LyricsOffsetMilliseconds = 40, ShowLyricsOffsetControl = true } };
    private readonly KHostUser _mike = new() { Name = "Mike" };
    private readonly Dictionary<Guid, string> _hostRows = [];
    private readonly HostsService _hosts;
    private readonly VenuesService _venues;

    public LyricsOffsetStepperHostTests()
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
        _venues = new VenuesService(NullLogger<VenuesService>.Instance, repository, Substitute.For<ICacheService>(), _broker, signups, _hosts);
        _venues.SelectVenueAsync(_stored.Id).GetAwaiter().GetResult();

        Services.AddSingleton(Substitute.For<IFlashService>());
        Services.AddSingleton<IVenuesService>(_venues);
        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddScoped<KHost.UserInterface.Services.SelectedVenueChanges>();
        Services.AddSingleton<IHostsService>(_hosts);
    }

    [Fact]
    public async Task NoHost_StepsTheVenuesOffset()
    {
        var cut = Render<LyricsOffsetStepper>(p => p.Add(s => s.SongHasTimedLyrics, true));

        await cut.Find(Later).ClickAsync(new());

        Assert.Equal(50, _stored.Settings.LyricsOffsetMilliseconds);
    }

    [Fact]
    public async Task AHostWhoKeepsTheirOwnOffset_StepsTheirsAndLeavesTheVenues()
    {
        _hostRows[_mike.Id] = """{"LyricsOffsetMilliseconds":-80}""";
        await _hosts.SelectHostAsync(_mike.Id);
        var cut = Render<LyricsOffsetStepper>(p => p.Add(s => s.SongHasTimedLyrics, true));
        Assert.Equal("−80 ms", cut.Find(Value).TextContent.Trim());

        await cut.Find(Later).ClickAsync(new());

        Assert.Equal(-70, (await _hosts.ReadOverridesAsync(_mike.Id))["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.Equal(40, _stored.Settings.LyricsOffsetMilliseconds);
        Assert.Equal("−70 ms", cut.Find(Value).TextContent.Trim());
    }

    /// <summary>A host who left the offset to the venue makes it theirs; the venue's stays as it was.</summary>
    [Fact]
    public async Task AHostWhoLeftTheOffsetToTheVenue_MakesItTheirs_AndLeavesTheVenues()
    {
        _hostRows[_mike.Id] = """{"TippingEnabled":false}""";
        await _hosts.SelectHostAsync(_mike.Id);
        var cut = Render<LyricsOffsetStepper>(p => p.Add(s => s.SongHasTimedLyrics, true));

        await cut.Find(Later).ClickAsync(new());

        var theirs = await _hosts.ReadOverridesAsync(_mike.Id);
        Assert.Equal(50, theirs["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.False(theirs["TippingEnabled"]!.GetValue<bool>());
        Assert.Equal(40, _stored.Settings.LyricsOffsetMilliseconds);
        Assert.True(_stored.Settings.TippingEnabled);
    }

    /// <summary>Whether it shows is the setting in effect too: a host who turns it off has none at any
    /// venue, and one who turns it on has it where the venue leaves it off.</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task AHostsOwnShowSetting_DecidesWhetherItShows(bool venueShows, bool hostShows, bool shown)
    {
        _stored.Settings.ShowLyricsOffsetControl = venueShows;
        _hostRows[_mike.Id] = $$"""{"ShowLyricsOffsetControl":{{(hostShows ? "true" : "false")}}}""";
        await _hosts.SelectHostAsync(_mike.Id);

        var cut = Render<LyricsOffsetStepper>(p => p.Add(s => s.SongHasTimedLyrics, true));

        Assert.Equal(shown, cut.FindAll(".kh-lyrics-offset").Count == 1);
    }
}
