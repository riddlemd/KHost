using System.Text.Json.Nodes;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>With a host picked, the selected venue reads as what is in effect tonight, and a save of
/// that reading sends each change to whoever owns it.</summary>
public class VenuesServiceHostOverridesTests
{
    private readonly IVenuesRepository _repository = Substitute.For<IVenuesRepository>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeHosts _hosts = new();
    private readonly Venue _stored = new()
    {
        Name = "Bar 21",
        Settings = { LyricsOffsetMilliseconds = 40, TippingEnabled = true, MarqueeMessage = "Happy hour" },
    };
    private readonly List<Venue> _saved = [];
    private readonly VenuesService _service;

    public VenuesServiceHostOverridesTests()
    {
        // A fresh copy per read, as the database gives.
        _repository.ReadAsync(_stored.Id).Returns(_ => Task.FromResult<Venue?>(CopyOf(_stored)));
        _repository.UpdateAsync(Arg.Any<Venue>()).Returns(call =>
        {
            var venue = call.Arg<Venue>();
            _saved.Add(CopyOf(venue));
            _stored.Name = venue.Name;
            _stored.Settings = venue.Settings.Clone();
            return Task.CompletedTask;
        });

        var signups = new RemoteSignups(new MessageBroker(NullLogger<MessageBroker>.Instance), NullLogger<RemoteSignups>.Instance);
        _service = new VenuesService(NullLogger<VenuesService>.Instance, _repository, Substitute.For<ICacheService>(), _broker, signups, _hosts);
        _service.SelectVenueAsync(_stored.Id).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ReadSelectedVenue_NoHost_IsTheVenuesOwn()
    {
        var venue = await _service.ReadSelectedVenueAsync();

        Assert.Equal(40, venue!.Settings.LyricsOffsetMilliseconds);
    }

    [Fact]
    public async Task ReadSelectedVenue_WithAHost_LaysTheirSettingsOver()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });

        var venue = await _service.ReadSelectedVenueAsync();

        Assert.Equal(-80, venue!.Settings.LyricsOffsetMilliseconds);
        Assert.Equal("Happy hour", venue.Settings.MarqueeMessage);
    }

    /// <summary>Edit Venue and the Venues Manager read by id: the venue's own, host or not.</summary>
    [Fact]
    public async Task ReadById_WithAHost_IsStillTheVenuesOwn()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });

        var venue = await _service.ReadAsync(_stored.Id);

        Assert.Equal(40, venue!.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>The placement settings older readers use (the QR offer) follow the host's layout.</summary>
    [Fact]
    public async Task ReadSelectedVenue_AHostsLayout_BringsItsOlderPlacementWithIt()
    {
        var layout = ScreenLayouts.Resolve(new Venue.VenueSettings());
        var qr = layout.Find(ScreenItem.GuestQrCode);
        var host = new Venue.VenueSettings { ScreenLayout = layout };
        _stored.Settings.QrCodeSize = QrCodeSize.Small;
        qr.Size = ScreenItemSize.ExtraLarge;
        if (qr.Slot == ScreenSlot.Off) qr.Slot = ScreenSlot.Top;
        _hosts.Pick(VenueSettingsOverrides.Pick(host, ["ScreenLayout"]));

        var venue = await _service.ReadSelectedVenueAsync();

        Assert.Equal(QrCodeSize.ExtraLarge, venue!.Settings.QrCodeSize);
    }

    [Fact]
    public async Task Update_ASettingTheHostOverrides_GoesToTheHost()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });
        var venue = await _service.ReadSelectedVenueAsync();

        venue!.Settings.LyricsOffsetMilliseconds = -60;
        await _service.UpdateAsync(venue);

        Assert.Equal(-60, _hosts.Saved!["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.Equal(40, _stored.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>With a host picked, a changed setting is theirs, whether or not they kept it before:
    /// the venue changes only through Edit Venue's "Save to".</summary>
    [Fact]
    public async Task Update_ASettingTheHostDidNotKeep_BecomesTheirs_AndTheVenueIsNotWritten()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });
        var venue = await _service.ReadSelectedVenueAsync();

        venue!.Settings.MarqueeMessage = "Two for one";
        await _service.UpdateAsync(venue);

        Assert.Equal("Two for one", _hosts.Saved!["MarqueeMessage"]!.GetValue<string>());
        Assert.Equal(-80, _hosts.Saved!["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.NotEqual("Two for one", _stored.Settings.MarqueeMessage);
        Assert.Empty(_saved);
    }

    /// <summary>The leak this routing exists to stop: saving the reading must not write the host's
    /// values into the venue.</summary>
    [Fact]
    public async Task Update_TheVenueNeverReceivesTheHostsValues()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false });
        var venue = await _service.ReadSelectedVenueAsync();

        venue!.Settings.MarqueeMessage = "Two for one";
        venue.Name = "Bar 22";
        await _service.UpdateAsync(venue);

        var saved = Assert.Single(_saved);
        Assert.Equal(40, saved.Settings.LyricsOffsetMilliseconds);
        Assert.True(saved.Settings.TippingEnabled);
        Assert.NotEqual("Two for one", saved.Settings.MarqueeMessage);
        Assert.Equal("Bar 22", saved.Name);
    }

    [Fact]
    public async Task Update_EveryChangedSetting_IsTheHosts()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });
        var venue = await _service.ReadSelectedVenueAsync();

        venue!.Settings.LyricsOffsetMilliseconds = 10;
        venue.Settings.TippingEnabled = false;
        await _service.UpdateAsync(venue);

        Assert.Equal(["LyricsOffsetMilliseconds", "TippingEnabled"], _hosts.Saved!.Select(p => p.Key).Order());
        Assert.True(_stored.Settings.TippingEnabled);
        Assert.Equal(40, _stored.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>The same reading saved twice compares with what the first save left, not the read.</summary>
    [Fact]
    public async Task Update_TheSameReadingTwice_SendsOnlyTheSecondChange()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });
        var venue = await _service.ReadSelectedVenueAsync();
        venue!.Settings.MarqueeMessage = "One";
        await _service.UpdateAsync(venue);
        _stored.Settings.MarqueeMessage = "Changed elsewhere";

        venue.Settings.LyricsOffsetMilliseconds = 0;
        await _service.UpdateAsync(venue);

        Assert.Equal("Changed elsewhere", _stored.Settings.MarqueeMessage);
        Assert.Equal(0, _hosts.Saved!["LyricsOffsetMilliseconds"]!.GetValue<int>());
    }

    [Fact]
    public async Task Update_AReadingWithAHost_AnnouncesTheSelectedVenue()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });
        var venue = await _service.ReadSelectedVenueAsync();
        var raised = 0;
        using var _ = _broker.Subscribe<SelectedVenueChanged>(_ => raised++);

        venue!.Settings.LyricsOffsetMilliseconds = 0;
        await _service.UpdateAsync(venue);

        Assert.True(raised >= 1);
    }

    /// <summary>A venue read by id is saved as it is, as before hosts existed.</summary>
    [Fact]
    public async Task Update_AVenueReadById_IsSavedWhole()
    {
        _hosts.Pick(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });
        var venue = await _service.ReadAsync(_stored.Id);

        venue!.Settings.LyricsOffsetMilliseconds = 5;
        await _service.UpdateAsync(venue);

        Assert.Equal(5, _stored.Settings.LyricsOffsetMilliseconds);
        Assert.Null(_hosts.Saved);
    }

    private static Venue CopyOf(Venue venue) => new()
    {
        Id = venue.Id,
        Name = venue.Name,
        Enabled = venue.Enabled,
        Settings = venue.Settings.Clone(),
    };

    private sealed class FakeHosts : IHostsService
    {
        private static readonly Guid HostId = Guid.NewGuid();
        private JsonObject _overrides = [];

        public JsonObject? Saved { get; private set; }

        public Guid? SelectedHostId { get; private set; }

        public HostSelection? Selected => SelectedHostId is { } id ? new HostSelection(id, "Mike", (JsonObject)_overrides.DeepClone()) : null;

        public void Pick(JsonObject overrides)
        {
            SelectedHostId = HostId;
            _overrides = overrides;
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task<IReadOnlyList<KHostUser>> ReadHostsAsync() => Task.FromResult<IReadOnlyList<KHostUser>>([]);

        public Task SelectHostAsync(Guid? userId) => Task.CompletedTask;

        public Task<JsonObject> ReadOverridesAsync(Guid userId) => Task.FromResult((JsonObject)_overrides.DeepClone());

        public Task SaveOverridesAsync(Guid userId, JsonObject overrides)
        {
            Saved = (JsonObject)overrides.DeepClone();
            _overrides = (JsonObject)overrides.DeepClone();
            return Task.CompletedTask;
        }
    }
}
