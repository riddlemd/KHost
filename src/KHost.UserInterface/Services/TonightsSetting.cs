using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;

namespace KHost.UserInterface.Services;

/// <summary>Saves a venue setting changed from a dashboard shortcut: as tonight's host's own when a
/// host is picked, else on the selected venue.</summary>
/// <remarks>The same rule as a save through <see cref="IVenuesService.UpdateAsync"/> of the venue in
/// effect: with a host picked a change is theirs from the first click, and the venue row is never
/// written. Either save announces the change, so every reader of the venue reads it again.</remarks>
public static class TonightsSetting
{
    /// <summary>Applies <paramref name="change"/> to the settings in effect and saves what it changed.</summary>
    /// <returns>False with no venue selected (nowhere to keep it), else true, saved or already so.</returns>
    public static async Task<bool> SaveAsync(IVenuesService venues, IHostsService? hosts, Action<Venue.VenueSettings> change)
    {
        // Read again rather than kept from the last render: the venue may have been edited since,
        // and only what the shortcut changes is its to save.
        if (await venues.ReadSelectedVenueAsync() is not { } venue)
            return false;

        if (hosts?.Selected is not { } host)
        {
            var before = VenueSettingsOverrides.ToJson(venue.Settings);
            change(venue.Settings);
            if (VenueSettingsOverrides.ChangedKeys(before, VenueSettingsOverrides.ToJson(venue.Settings)).Count > 0)
                await venues.UpdateAsync(venue);
            return true;
        }

        var after = venue.Settings.Clone();
        change(after);
        var now = VenueSettingsOverrides.ToJson(after);
        var changed = VenueSettingsOverrides.ChangedKeys(VenueSettingsOverrides.ToJson(venue.Settings), now);
        if (changed.Count == 0)
            return true;

        // Everything else they keep stays theirs.
        await hosts.UpdateOverridesAsync(host.Id, VenueSettingsOverrides.Pick(after, changed));
        return true;
    }
}
