using KHost.Abstractions.Services;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Startup;

// MIGRATION: venue PromptBeforeRemovingSinger/Performance -> App Settings Interface ticks;
//   remove when no supported update path starts before 2.4.0; drop its call in HostInitialization
/// <summary>Carries the selected venue's two "ask before removing" ticks into App Settings, so an
/// install from before they moved there keeps asking, or not asking, as it did.</summary>
/// <remarks>Runs after the venue is restored. Once only: both are written even when they match the
/// default, so a later start, with another venue selected, leaves what App Settings holds alone.
/// With no venue selected (a new install) nothing is written and the defaults apply.</remarks>
internal sealed class RemovalPromptsMigration
{
    private readonly AppSettingsService _appSettings;
    private readonly IVenuesService _venues;
    private readonly ILogger<RemovalPromptsMigration> _logger;

    public RemovalPromptsMigration(
        AppSettingsService appSettings, IVenuesService venues, ILogger<RemovalPromptsMigration> logger)
    {
        _appSettings = appSettings;
        _venues = venues;
        _logger = logger;
    }

    public async Task RunAsync()
    {
        if (_appSettings.RemovalPromptsSaved)
            return;

        if (await _venues.ReadSelectedVenueAsync() is not { } venue)
            return;

        // The venue's retired ticks: read here, once, and nowhere else.
        var (singer, song) = (venue.Settings.PromptBeforeRemovingSinger, venue.Settings.PromptBeforeRemovingPerformance);

        await _appSettings.SaveRemovalPromptsAsync(singer, song);

        _logger.LogInformation(
            "Ask before removing (singer {Singer}, song {Song}) carried from venue {VenueId} into App Settings", singer, song, venue.Id);
    }
}
