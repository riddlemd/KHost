using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using KHost.Common.Display;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Hosts;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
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
    private readonly INightLog? _nightLog;

    // Every venue handed out with a host's overrides on it, against its settings as handed out: a save
    // of one sends each change to whoever it belongs to. Weak, so a read
    // nobody saves is forgotten with the instance.
    private readonly ConditionalWeakTable<Venue, MergedRead> _merged = new();

    public VenuesService(ILogger<VenuesService> logger, IVenuesRepository repository, ICacheService cacheService, IMessageBroker broker, IRemoteSignups signups,
        IHostsService? hosts = null, INightLog? nightLog = null)
        : base(logger, repository, broker, new VenuesChanged())
    {
        _nightLog = nightLog;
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
        await RecordVenueAsync(id);
        _broker.Announce(new SelectedVenueChanged());
    }

    /// <remarks>Its <see cref="Venue.VenueSettings.AllowGuestRemote"/> reports the queue's lock
    /// (<see cref="IRemoteSignups"/>), which the venue no longer stores: plugins built before the move
    /// read sign-ups there.
    ///
    /// <para>With a host picked (<see cref="IHostsService"/>), a copy with the host's own settings laid
    /// over the venue's: what is in effect tonight, for every reader and plugin alike. Saving that copy
    /// through <see cref="UpdateAsync"/> sends every changed setting to the host, even one who kept no
    /// settings before, and only the venue's own fields to the venue.
    /// <see cref="IRepositoryService{T}.ReadAsync"/> stays the venue's own.</para></remarks>
    public async Task<Venue?> ReadSelectedVenueAsync()
    {
        if (SelectedVenueId is not { } id)
            return null;

        var venue = await ReadAsync(id);
        if (venue is null)
            return null;

        // Any host, even one who keeps nothing yet (the copy then equals the venue): a save of this
        // reading must still make the change theirs rather than the venue's for everyone.
        if (_hosts?.Selected is { } host)
        {
            var merged = Merge(venue, host);
            // MIGRATION: venue-stored AllowGuestRemote -> IRemoteSignups lock; remove at contracts 2.0 with Venue.VenueSettings.AllowGuestRemote (both copies below)
            merged.Settings.AllowGuestRemote = _signups.IsOpen;

            // Taken last, so a caller who changes nothing saves nothing.
            _merged.AddOrUpdate(merged, new MergedRead(VenueSettingsOverrides.ToJson(merged.Settings)));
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
        await RecordVenueAsync(venueId);

        _broker.Announce(new SelectedVenueChanged());
    }

    /// <summary>Notes the venue in the night log, by name, since the log outlives a rename.</summary>
    private async Task RecordVenueAsync(Guid? venueId)
    {
        if (_nightLog is null) return;

        try
        {
            var name = venueId is { } id ? (await Repository.ReadAsync(id))?.Name : null;
            _nightLog.Record(new NightEvent { Kind = NightEventKind.VenueSelected, VenueId = venueId, Note = name });
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Could not note the venue in the night log");
        }
    }

    public override Task<Venue> CreateAsync(Venue entity)
    {
        ClampToRange(entity);

        return base.CreateAsync(entity);
    }

    /// <remarks>A venue read through <see cref="ReadSelectedVenueAsync"/> with a host picked is
    /// tonight's: each changed setting is saved as the host's, whether or not they kept it before,
    /// and only the venue's own fields (name, notes) reach the venue, which never receives a host's
    /// value. The host is the one picked at save time; with none picked by then, the changed settings
    /// alone go to the venue.</remarks>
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

        // Whoever is hosting now, not whoever was when it was read: a dialog left open across a change
        // of host must not write into the last host's settings.
        var host = hosts.SelectedHostId;

        // The venue's own fields are the venue's. Its settings are written from here only once no host
        // is picked, and then only what changed: the reading still carries the last host's values.
        if (await ReadAsync(entity.Id) is { } stored)
        {
            var settingsToVenue = host is null && changed.Count > 0;

            if (settingsToVenue || !SameOwnFields(stored, entity))
            {
                stored.Name = entity.Name;
                stored.NameFolded = entity.NameFolded;
                stored.Notes = entity.Notes;
                stored.Address = entity.Address;
                stored.Phone = entity.Phone;
                stored.Enabled = entity.Enabled;

                if (settingsToVenue)
                    stored.Settings = VenueSettingsOverrides.Merge(stored.Settings, VenueSettingsOverrides.Pick(entity.Settings, changed));

                await base.UpdateAsync(stored);
            }

            if (settingsToVenue)
                Logger.LogInformation("Saved {Settings} to venue {VenueId}: no host is picked now", string.Join(", ", changed), entity.Id);
        }

        if (host is { } hostId && changed.Count > 0)
        {
            await hosts.UpdateOverridesAsync(hostId, VenueSettingsOverrides.Pick(entity.Settings, changed));
            Logger.LogInformation("Saved {Settings} to host {UserId}, not venue {VenueId}", string.Join(", ", changed), hostId, entity.Id);
        }

        // The instance may be saved again; the next save compares with this one.
        _merged.AddOrUpdate(entity, read with { Settings = now });

        if (entity.Id == SelectedVenueId)
            _broker.Announce(new SelectedVenueChanged());
    }

    private static bool SameOwnFields(Venue a, Venue b)
        => a.Name == b.Name && a.Notes == b.Notes && a.Address == b.Address && a.Phone == b.Phone && a.Enabled == b.Enabled;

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

    private sealed record MergedRead(JsonObject Settings);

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
