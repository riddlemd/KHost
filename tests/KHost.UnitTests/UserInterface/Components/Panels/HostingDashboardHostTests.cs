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

/// <summary>The Hosting Dashboard settings that moved from App Settings to the venue follow
/// tonight's host where they keep their own, and the venue where they don't. The real venues and
/// hosts services, over stores in memory.</summary>
public class HostingDashboardHostTests : BunitContext
{
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue _stored = new() { Name = "Bar 21" };
    private readonly KHostUser _mike = new() { Name = "Mike" };
    private readonly Dictionary<Guid, string> _hostRows = [];
    private readonly HostsService _hosts;
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly KHostTestServices _defaults;

    public HostingDashboardHostTests()
    {
        _defaults = this.AddKHostTestDefaults(broker: _broker);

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
        repository.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(_ => new PaginatedResult<Venue> { Items = [_stored] });
        var signups = new RemoteSignups(_broker, NullLogger<RemoteSignups>.Instance);
        var venues = new VenuesService(NullLogger<VenuesService>.Instance, repository, Substitute.For<ICacheService>(), _broker, signups, _hosts);
        venues.SelectVenueAsync(_stored.Id).GetAwaiter().GetResult();

        Services.AddSingleton<IVenuesService>(venues);
        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddSingleton(_playback);
    }

    // --- Song controls ---

    private IRenderedComponent<SongControls> OpenSongControls()
    {
        _playback.CurrentPerformance.Returns(new Performance { SingerId = Guid.NewGuid() });
        var cut = Render<SongControls>();
        cut.Find(".kh-song-controls__trigger").Click();
        return cut;
    }

    [Fact]
    public void SongControls_NoHost_TakeTheVenues()
    {
        _stored.Settings.SongControlStyle = SongControlStyle.Dials;

        var cut = OpenSongControls();

        Assert.NotEmpty(cut.FindAll(".kh-song-control--dial"));
    }

    [Fact]
    public async Task SongControls_AHostWhoKeepsTheirOwn_TakeTheHosts()
    {
        _hostRows[_mike.Id] = """{"SongControlStyle":1}""";
        await _hosts.SelectHostAsync(_mike.Id);

        var cut = OpenSongControls();

        Assert.NotEmpty(cut.FindAll(".kh-song-control--dial"));
        Assert.Equal(SongControlStyle.Sliders, _stored.Settings.SongControlStyle);
    }

    /// <summary>Picking a host mid-show redraws the controls in their shape, no reload.</summary>
    [Fact]
    public async Task SongControls_AHostPicked_Redraw()
    {
        _hostRows[_mike.Id] = """{"SongControlStyle":1}""";
        var cut = OpenSongControls();
        Assert.Empty(cut.FindAll(".kh-song-control--dial"));

        await _hosts.SelectHostAsync(_mike.Id);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".kh-song-control--dial")));
    }

    // --- The Singer Queue's estimated wait ---

    private readonly KHostUser _ann = new() { Name = "Ann" };
    private readonly KHostUser _bob = new() { Name = "Bob" };

    /// <summary>Ann has a 4:05 song queued, so Bob's wait is 4:05 before any changeover or rounding.</summary>
    private IRenderedComponent<SingerQueuePanel> RenderQueue()
    {
        var song = new Media { Id = Guid.NewGuid(), Title = "Song", FilePath = "/media/song.mp4", Duration = TimeSpan.FromSeconds(245) };
        _defaults.Media.ReadAsync(song.Id).Returns(song);
        _defaults.Media.ReadsMany(id => id == song.Id ? song : null);

        var queue = Substitute.For<ISingerQueueService>();
        queue.Users.Returns(_ => [_ann, _bob]);
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([new Performance { Id = Guid.NewGuid(), SingerId = _ann.Id, MediaId = song.Id }]);

        Services.AddSingleton(queue);
        Services.AddSingleton(performances);

        return Render<SingerQueuePanel>();
    }

    private static string? BobsWait(IRenderedComponent<SingerQueuePanel> panel)
        => panel.FindAll(".kh-singer-queue-panel__singer-queue__singer__info")[1]
            .QuerySelector(".kh-singer-queue-panel__stat--wait")?.TextContent.Trim();

    [Fact]
    public async Task EstimateRounding_AHostWhoKeepsTheirOwn_RoundsTheirWay()
    {
        _hostRows[_mike.Id] = """{"EstimatedWaitRounding":3}""";
        await _hosts.SelectHostAsync(_mike.Id);

        var panel = RenderQueue();

        panel.WaitForAssertion(() => Assert.Equal("10 min", BobsWait(panel)));
        Assert.Equal(EstimatedWaitRounding.Off, _stored.Settings.EstimatedWaitRounding);
    }

    [Fact]
    public void EstimateRounding_NoHost_TakesTheVenues()
    {
        _stored.Settings.EstimatedWaitRounding = EstimatedWaitRounding.FiveMinutes;

        var panel = RenderQueue();

        panel.WaitForAssertion(() => Assert.Equal("5 min", BobsWait(panel)));
    }

    [Fact]
    public async Task Changeover_AHostWhoKeepsTheirOwn_AddsTheirs()
    {
        _hostRows[_mike.Id] = """{"EstimatedWaitGapSeconds":60}""";
        await _hosts.SelectHostAsync(_mike.Id);

        var panel = RenderQueue();

        panel.WaitForAssertion(() => Assert.Equal("05:05", BobsWait(panel)));
        Assert.Equal(0, _stored.Settings.EstimatedWaitGapSeconds);
    }

    [Fact]
    public void Changeover_NoHost_AddsTheVenues()
    {
        _stored.Settings.EstimatedWaitGapSeconds = 30;

        var panel = RenderQueue();

        panel.WaitForAssertion(() => Assert.Equal("04:35", BobsWait(panel)));
    }

    // --- Song Search's default mode ---

    private IRenderedComponent<MediaSearchPanel> RenderSearch()
    {
        var local = Substitute.For<IMediaProvider>();
        local.SourceName.Returns(KHost.UserInterface.Models.SearchModes.Local);
        local.DisplayName.Returns("Local");
        var example = Substitute.For<IMediaProvider>();
        example.SourceName.Returns("ExampleMediaProvider");
        example.DisplayName.Returns("Example");
        IReadOnlyList<IMediaProvider> providers = [local, example];

        var search = Substitute.For<IMediaSearchService>();
        search.Providers.Returns(providers);
        var queue = Substitute.For<ISingerQueueService>();
        queue.Users.Returns(_ => []);
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);

        Services.AddSingleton(search);
        Services.AddSingleton(queue);
        Services.AddSingleton(performances);
        Services.AddSingleton<KHost.UserInterface.Services.IControlState>(new KHost.UserInterface.Services.ControlState());
        Services.AddSingleton(Substitute.For<ICacheService>());

        return Render<MediaSearchPanel>();
    }

    [Fact]
    public async Task DefaultSearchMode_AHostWhoKeepsTheirOwn_StartsSongSearchThere()
    {
        _hostRows[_mike.Id] = """{"DefaultSearchMode":"ExampleMediaProvider"}""";
        await _hosts.SelectHostAsync(_mike.Id);

        var panel = RenderSearch();

        Assert.Equal("Example", panel.Find(".kh-split-btn__primary").TextContent.Trim());
        Assert.Null(_stored.Settings.DefaultSearchMode);
    }

    [Fact]
    public void DefaultSearchMode_NoHost_TakesTheVenues()
    {
        _stored.Settings.DefaultSearchMode = "ExampleMediaProvider";

        var panel = RenderSearch();

        Assert.Equal("Example", panel.Find(".kh-split-btn__primary").TextContent.Trim());
    }
}
