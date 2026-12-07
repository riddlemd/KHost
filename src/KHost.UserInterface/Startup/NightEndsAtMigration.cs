using KHost.Abstractions.Services;
using KHost.Common.Chronography;
using KHost.Domain.Services;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Startup;

/// <summary>Gives every venue the "Night ends at" App Settings held before it moved to the venue, so
/// an install from before the move counts tonight from the time it always did.</summary>
/// <remarks>Runs after the venue is restored and before anything counts a night. Once only: the old
/// key is taken out of App Settings when every venue has it, so a venue's own later choice is never
/// written over; a venue that will not save leaves the key for the next start. 4:00 am, or a value
/// naming no time (which read as 4:00 am), is what a venue naming no cut-off already counts from,
/// so it is dropped without touching one.</remarks>
internal sealed class NightEndsAtMigration
{
    private const string Section = "Show";
    private const string Key = "NightEndsAt";

    private readonly AppSettingsService _appSettings;
    private readonly IVenuesService _venues;
    private readonly ILogger<NightEndsAtMigration> _logger;

    public NightEndsAtMigration(AppSettingsService appSettings, IVenuesService venues, ILogger<NightEndsAtMigration> logger)
    {
        _appSettings = appSettings;
        _venues = venues;
        _logger = logger;
    }

    public async Task RunAsync()
    {
        if (_appSettings.ReadRetired(Section, Key) is not { } saved)
            return;

        var endsAt = ShowNightClock.ReadNightEndsAt(saved);
        if (endsAt != ShowNight.DefaultEndsAt)
        {
            var venues = (await _venues.ReadAllAsync(pageSize: 0)).Items;
            foreach (var venue in venues)
            {
                venue.Settings.NightEndsAt = endsAt;
                await _venues.UpdateAsync(venue);
            }

            _logger.LogInformation("Night ends at {NightEndsAt} carried from App Settings to {Count} venue(s)", endsAt, venues.Count);
        }

        await _appSettings.RemoveRetiredAsync(Section, Key);
    }
}
