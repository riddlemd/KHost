using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using KHost.Common.Display;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Hosts;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

public class VenuesService : BaseSearchableRepositoryService<Venue, IVenuesRepository>, IVenuesService
{
    private const string _cacheKey = "selected-venue";

    private readonly ICacheService _cacheService;
    private readonly IMessageBroker _broker;

    public Guid? SelectedVenueId { get; private set; }

    private readonly IRemoteSignups _signups;
    private readonly IHostsService? _hosts;

    // Every venue handed out with a host's overrides on it, against its settings as handed out and
    // whose they were: a save of one sends each change to whoever it belongs to. Weak, so a read
    // nobody saves is forgotten with the instance.
    private readonly ConditionalWeakTable<Venue, MergedRead> _merged = new();

    public VenuesService(ILogger<VenuesService> logger, IVenuesRepository repository, ICacheService cacheService, IMessageBroker broker, IRemoteSignups signups,
        IHostsService? hosts = null)
        : base(logger, repository, broker, new VenuesChanged())
    {
        _broker = broker;
        _cacheService = cacheService;
        _signups = signups;
        _hosts = hosts;
    }

    public async Task InitializeAsync()
    {
        var cached = await _cacheService.LoadAsync<Guid?>(_cacheKey);

        if (cached is not { } id)
        {
            Logger.LogInformation("No previously selected venue; falling back to the first enabled venue");
            await SelectFirstAvailableVenueAsync(staleSelectionCached: false);
            return;
        }

        // The venue may have been deleted since it was cached.
        if (await ReadAsync(id) is null)
        {
            Logger.LogWarning("Cached venue {VenueId} no longer exists; falling back", id);
            await SelectFirstAvailableVenueAsync(staleSelectionCached: true);
            return;
        }

        SelectedVenueId = id;
        Logger.LogInformation("Selected venue restored: {VenueId}", id);
        _broker.Announce(new SelectedVenueChanged());
    }

    /// <remarks>Its <see cref="Venue.VenueSettings.AllowGuestRemote"/> reports the queue's lock
    /// (<see cref="IRemoteSignups"/>), which the venue no longer stores: plugins built before the move
    /// read sign-ups there.
    ///
    /// <para>With a host picked (<see cref="IHostsService"/>), a copy with the host's own settings laid
    /// over the venue's: what is in effect tonight, for every reader and plugin alike. Saving that copy
    /// through <see cref="UpdateAsync"/> sends a change to a setting the host overrides to the host,
    /// and anything else to the venue. <see cref="IRepositoryService{T}.ReadAsync"/> stays the venue's
    /// own.</para></remarks>
    public async Task<Venue?> ReadSelectedVenueAsync()
    {
        if (SelectedVenueId is not { } id)
            return null;

        var venue = await ReadAsync(id);
        if (venue is null)
            return null;

        if (_hosts?.Selected is { Overrides.Count: > 0 } host)
        {
            var merged = Merge(venue, host);
            merged.Settings.AllowGuestRemote = _signups.IsOpen;

            // Taken last, so a caller who changes nothing saves nothing.
            _merged.AddOrUpdate(merged, new MergedRead(host.Id, VenueSettingsOverrides.ToJson(merged.Settings)));
            return merged;
        }

        venue.Settings.AllowGuestRemote = _signups.IsOpen;

        return venue;
    }

    public async Task SelectVenueAsync(Guid? venueId)
    {
        SelectedVenueId = venueId;

        if (venueId is { } id)
            Logger.LogInformation("Venue selected: {VenueId}", id);
        else
            Logger.LogInformation("Venue selection cleared");

        await _cacheService.SaveAsync(_cacheKey, venueId);

        _broker.Announce(new SelectedVenueChanged());
    }

    public override Task<Venue> CreateAsync(Venue entity)
    {
        ClampToRange(entity);

        return base.CreateAsync(entity);
    }

    /// <remarks>A venue read through <see cref="ReadSelectedVenueAsync"/> with a host's settings on it
    /// is split: each changed setting the host overrides is saved as the host's, everything else
    /// (other settings, the name, notes) to the venue, which never receives a host's value.</remarks>
    public override async Task UpdateAsync(Venue entity)
    {
        ClampToRange(entity);

        if (_hosts is not null && _merged.TryGetValue(entity, out var read))
        {
            await UpdateMergedAsync(entity, read, _hosts);
            return;
        }

        await base.UpdateAsync(entity);

        // The room's audio baseline lives on the selected venue, so only an edit to that one has
        // any business reaching the screens.
        if (entity.Id == SelectedVenueId)
            _broker.Announce(new SelectedVenueChanged());
    }
    
    public override async Task<bool> DeleteAsync(Guid id)
    {
        if (SelectedVenueId == id)
        {
            Logger.LogWarning("Refused to delete venue {VenueId} because it is currently selected", id);
            return false;
        }

        return await base.DeleteAsync(id);
    }

    /// <summary>Every caller saves through here — the dialog, the setup wizard, a plugin — and the
    /// number input's own min/max is only advice to a browser.</summary>
    private static void ClampToRange(Venue venue)
    {
        var settings = venue.Settings;

        settings.QrCodeSafeZone = Math.Clamp(settings.QrCodeSafeZone, 0, 8);
        settings.QrCodeOffset = Math.Clamp(settings.QrCodeOffset, 0, 20);
        settings.RemoteSongLimit = Math.Clamp(settings.RemoteSongLimit, 0, 99);

        if (settings.QueueRotation is { } rotation)
        {
            // A negative weight would invert what the weighted-fair mode rewards.
            rotation.DropFixedIndex = Math.Clamp(rotation.DropFixedIndex, 0, 100);
            rotation.FirstTimeBoostSlots = Math.Clamp(rotation.FirstTimeBoostSlots, 1, 20);
            rotation.CoolDownSlots = Math.Clamp(rotation.CoolDownSlots, 0, 20);
            rotation.WeightedFairWaitWeight = Math.Clamp(rotation.WeightedFairWaitWeight, 0, 10);
            rotation.WeightedFairSongCountWeight = Math.Clamp(rotation.WeightedFairSongCountWeight, 0, 10);
        }
    }

    private async Task UpdateMergedAsync(Venue entity, MergedRead read, IHostsService hosts)
    {
        var now = VenueSettingsOverrides.ToJson(entity.Settings);
        var changed = VenueSettingsOverrides.ChangedKeys(read.Settings, now);

        var overrides = await hosts.ReadOverridesAsync(read.HostId);
        var toHost = changed.Where(overrides.ContainsKey).ToList();
        var toVenue = changed.Except(toHost).ToList();

        // The venue as stored, taking only what is the venue's: never a host's value.
        if (await ReadAsync(entity.Id) is { } stored)
        {
            stored.Name = entity.Name;
            stored.NameFolded = entity.NameFolded;
            stored.Notes = entity.Notes;
            stored.Address = entity.Address;
            stored.Phone = entity.Phone;
            stored.Enabled = entity.Enabled;
            stored.Settings = VenueSettingsOverrides.Merge(stored.Settings, VenueSettingsOverrides.Pick(entity.Settings, toVenue));

            await base.UpdateAsync(stored);
        }

        if (toHost.Count > 0)
        {
            foreach (var key in toHost)
                overrides[key] = now[key]?.DeepClone();

            await hosts.SaveOverridesAsync(read.HostId, overrides);
            Logger.LogInformation("Saved {Settings} to host {UserId}, not venue {VenueId}", string.Join(", ", toHost), read.HostId, entity.Id);
        }

        // The instance may be saved again; the next save compares with this one.
        _merged.AddOrUpdate(entity, read with { Settings = now });

        if (entity.Id == SelectedVenueId)
            _broker.Announce(new SelectedVenueChanged());
    }

    /// <summary>A copy of <paramref name="venue"/> wearing the host's settings.</summary>
    private static Venue Merge(Venue venue, HostSelection host)
    {
        var settings = VenueSettingsOverrides.Merge(venue.Settings, host.Overrides);

        // The older placement settings mirror the layout for anything still reading them (the QR
        // offer, plugin displays), so a host's layout brings its own mirror with it.
        if (host.Overrides.ContainsKey(nameof(Venue.VenueSettings.ScreenLayout)) && settings.ScreenLayout is { } layout)
            ScreenLayouts.WriteLegacy(settings, layout);

        return new Venue
        {
            Id = venue.Id,
            Name = venue.Name,
            NameFolded = venue.NameFolded,
            Notes = venue.Notes,
            Address = venue.Address,
            Phone = venue.Phone,
            Enabled = venue.Enabled,
            Settings = settings,
        };
    }

    private sealed record MergedRead(Guid HostId, JsonObject Settings);

    private async Task SelectFirstAvailableVenueAsync(bool staleSelectionCached)
    {
        var venues = await ReadAllAsync(pageNumber: 1, pageSize: 1000);
        var first = venues.Items.FirstOrDefault(v => v.Enabled) ?? venues.Items.FirstOrDefault();

        if (first is not null)
        {
            await SelectVenueAsync(first.Id);
            return;
        }

        // A fresh install has none until the setup wizard creates the first, which selects it.
        Logger.LogInformation("No venue selected yet; none exists");

        // A deleted venue's id stays cached otherwise, and every start warns about it again.
        if (staleSelectionCached)
            await SelectVenueAsync(null);
    }

}
