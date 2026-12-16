using System.Text.Json.Nodes;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Hosts;

/// <summary>Picking tonight's host: who can be picked, remembering the pick, and falling back to no
/// host when the pick no longer stands.</summary>
public class HostsServiceTests : IDisposable
{
    private readonly IUserGroupsRepository _groups = Substitute.For<IUserGroupsRepository>();
    private readonly IHostSettingsRepository _settings = Substitute.For<IHostSettingsRepository>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly List<KHostUser> _members = [];
    private readonly Dictionary<Guid, string> _stored = [];
    private TaskCompletionSource<IReadOnlyList<KHostUser>>? _heldGroupRead;
    private readonly HostsService _service;

    public HostsServiceTests()
    {
        _groups.GetAllUsersInGroupAsync(HostsGroup.Id).Returns(_ =>
            _heldGroupRead is { } held ? held.Task : Task.FromResult<IReadOnlyList<KHostUser>>([.. _members]));
        _settings.ReadOverridesAsync(Arg.Any<Guid>()).Returns(call => Task.FromResult(_stored.GetValueOrDefault(call.Arg<Guid>())));
        _settings.SaveOverridesAsync(Arg.Any<Guid>(), Arg.Any<string>())
            .Returns(call => { _stored[call.ArgAt<Guid>(0)] = call.ArgAt<string>(1); return Task.CompletedTask; });

        _service = new HostsService(_groups, _settings, _cache, _broker, NullLogger<HostsService>.Instance);
    }

    public void Dispose()
    {
        _service.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task ReadHosts_ListsTheHostsGroupByName()
    {
        _members.AddRange([new KHostUser { Name = "zoë" }, new KHostUser { Name = "Mike" }, new KHostUser { Name = "anna" }]);

        Assert.Equal(["anna", "Mike", "zoë"], (await _service.ReadHostsAsync()).Select(u => u.Name));
    }

    [Fact]
    public async Task SelectHost_RemembersThePickAndCarriesTheirOverrides()
    {
        var mike = AddHost("Mike", """{"LyricsOffsetMilliseconds":-80}""");

        await _service.SelectHostAsync(mike.Id);

        Assert.Equal(mike.Id, _service.SelectedHostId);
        Assert.Equal(["LyricsOffsetMilliseconds"], _service.Selected!.Keys);
        Assert.Equal("Mike", _service.Selected.Name);
        await _cache.Received(1).SaveAsync("selected-host", (Guid?)mike.Id);
    }

    [Fact]
    public async Task SelectHost_None_ForgetsThePick()
    {
        var mike = AddHost("Mike");
        await _service.SelectHostAsync(mike.Id);

        await _service.SelectHostAsync(null);

        Assert.Null(_service.SelectedHostId);
        await _cache.Received(1).SaveAsync("selected-host", (Guid?)null);
    }

    [Fact]
    public async Task SelectHost_SomeoneOutsideTheGroup_PicksNoHost()
    {
        AddHost("Anna");

        await _service.SelectHostAsync(Guid.NewGuid());

        Assert.Null(_service.SelectedHostId);
    }

    /// <summary>Every reader of the venue must hear that what is in effect changed.</summary>
    [Fact]
    public async Task SelectHost_AnnouncesTheHostAndTheVenue()
    {
        var mike = AddHost("Mike");
        var (hosts, venues) = (0, 0);
        using var a = _broker.Subscribe<SelectedHostChanged>(_ => hosts++);
        using var b = _broker.Subscribe<SelectedVenueChanged>(_ => venues++);

        await _service.SelectHostAsync(mike.Id);

        Assert.Equal((1, 1), (hosts, venues));
    }

    [Fact]
    public async Task Initialize_RestoresTheRememberedHost()
    {
        var mike = AddHost("Mike");
        _cache.LoadAsync<Guid?>("selected-host").Returns(mike.Id);

        await _service.InitializeAsync();

        Assert.Equal(mike.Id, _service.SelectedHostId);
    }

    [Fact]
    public async Task Initialize_ARememberedHostWhoLeftTheGroup_FallsBackToNoHost()
    {
        AddHost("Anna");
        _cache.LoadAsync<Guid?>("selected-host").Returns(Guid.NewGuid());

        await _service.InitializeAsync();

        Assert.Null(_service.SelectedHostId);
        await _cache.Received(1).SaveAsync("selected-host", (Guid?)null);
    }

    [Fact]
    public async Task Initialize_NothingRemembered_IsNoHost()
    {
        await _service.InitializeAsync();

        Assert.Null(_service.SelectedHostId);
    }

    [Fact]
    public async Task TheSelectedHostLeavingTheGroup_FallsBackToNoHost()
    {
        var mike = AddHost("Mike");
        AddHost("Anna");
        await _service.SelectHostAsync(mike.Id);
        _members.Remove(mike);

        await _service.RefreshSelectionAsync();

        Assert.Null(_service.SelectedHostId);
    }

    /// <summary>The removal's re-read is slow; a host picked meanwhile is a fresh choice and stays.</summary>
    [Fact]
    public async Task AHostPickedWhileARemovedHostIsBeingReRead_StaysSelected()
    {
        var anna = AddHost("Anna");
        var mike = AddHost("Mike");
        await _service.SelectHostAsync(anna.Id);
        _members.Remove(anna);

        var held = _heldGroupRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = _service.RefreshSelectionAsync();
        _heldGroupRead = null;
        await _service.SelectHostAsync(mike.Id).WaitAsync(TimeSpan.FromSeconds(5));

        held.SetResult([mike]);
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(mike.Id, _service.SelectedHostId);
        await _cache.DidNotReceive().SaveAsync("selected-host", (Guid?)null);
    }

    [Fact]
    public async Task TheSelectedHostRenamed_ReadsTheNewName()
    {
        var mike = AddHost("Mike");
        await _service.SelectHostAsync(mike.Id);
        mike.Name = "Michael";

        await _service.RefreshSelectionAsync();

        Assert.Equal("Michael", _service.Selected!.Name);
    }

    [Fact]
    public async Task SaveOverrides_ForTheSelectedHost_IsInEffectAtOnce()
    {
        var mike = AddHost("Mike");
        await _service.SelectHostAsync(mike.Id);
        var venues = 0;
        using var _ = _broker.Subscribe<SelectedVenueChanged>(_ => venues++);

        await _service.SaveOverridesAsync(mike.Id, new JsonObject { ["TippingEnabled"] = false });

        Assert.Equal(["TippingEnabled"], _service.Selected!.Keys);
        Assert.Equal(1, venues);
    }

    [Fact]
    public async Task SaveOverrides_DropsKeysTheSettingsDoNotHave()
    {
        var mike = AddHost("Mike");

        await _service.SaveOverridesAsync(mike.Id, new JsonObject { ["TippingEnabled"] = false, ["Gone"] = 1 });

        Assert.Equal(["TippingEnabled"], (await _service.ReadOverridesAsync(mike.Id)).Select(p => p.Key));
    }

    [Fact]
    public async Task ReadOverrides_Unreadable_IsNone()
    {
        var mike = AddHost("Mike", "{not json");

        Assert.Empty(await _service.ReadOverridesAsync(mike.Id));
    }

    /// <summary>The copy handed out is the caller's: changing it changes nothing in effect.</summary>
    [Fact]
    public async Task Selected_IsACopy()
    {
        var mike = AddHost("Mike", """{"TippingEnabled":false}""");
        await _service.SelectHostAsync(mike.Id);

        _service.Selected!.Overrides.Remove("TippingEnabled");

        Assert.Equal(["TippingEnabled"], _service.Selected!.Keys);
    }

    private KHostUser AddHost(string name, string? overrides = null)
    {
        var user = new KHostUser { Name = name };
        _members.Add(user);
        if (overrides is not null)
            _stored[user.Id] = overrides;
        return user;
    }
}
