using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

public class VenuesService : BaseSearchableRepositoryService<Venue, IVenuesRepository>, IVenuesService
{
    private const string _cacheKey = "selected-venue";

    private readonly ICacheService _cacheService;
    private readonly IMessageBroker _broker;

    public Guid? SelectedVenueId { get; private set; }

    private readonly IRemoteSignups _signups;

    public VenuesService(ILogger<VenuesService> logger, IVenuesRepository repository, ICacheService cacheService, IMessageBroker broker, IRemoteSignups signups)
        : base(logger, repository, broker, new VenuesChanged())
    {
        _broker = broker;
        _cacheService = cacheService;
        _signups = signups;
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
    /// read sign-ups there.</remarks>
    public async Task<Venue?> ReadSelectedVenueAsync()
    {
        if (SelectedVenueId is not { } id)
            return null;

        var venue = await ReadAsync(id);
        if (venue is not null)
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

    public override async Task UpdateAsync(Venue entity)
    {
        ClampToRange(entity);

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
