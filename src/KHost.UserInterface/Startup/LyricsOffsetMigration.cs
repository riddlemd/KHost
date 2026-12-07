using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Startup;

/// <summary>Gives every venue the lyrics offset App Settings held before it moved to the venue, so
/// an install from before the move shows its words where it always did.</summary>
/// <remarks>Runs after the venue is restored. Once only: the old key is taken out of App Settings
/// when every venue has it, so a venue's own later offset is never written over; a venue that will
/// not save leaves the key for the next start. None, or a value naming no number (which read as
/// none), is what a venue already has, so it is dropped without touching one.</remarks>
internal sealed class LyricsOffsetMigration
{
    private const string Section = "Playback";
    private const string Key = "LyricsOffsetMilliseconds";

    private readonly AppSettingsService _appSettings;
    private readonly IVenuesService _venues;
    private readonly ILogger<LyricsOffsetMigration> _logger;

    public LyricsOffsetMigration(AppSettingsService appSettings, IVenuesService venues, ILogger<LyricsOffsetMigration> logger)
    {
        _appSettings = appSettings;
        _venues = venues;
        _logger = logger;
    }

    public async Task RunAsync()
    {
        if (_appSettings.ReadRetired(Section, Key) is not { } saved)
            return;

        // As every song honoured it: one past the limit was the limit.
        var offset = int.TryParse(saved, out var milliseconds) ? LyricsOffset.ClampMilliseconds(milliseconds) : 0;
        if (offset != 0)
        {
            var venues = (await _venues.ReadAllAsync(pageSize: 0)).Items;
            foreach (var venue in venues)
            {
                venue.Settings.LyricsOffsetMilliseconds = offset;
                await _venues.UpdateAsync(venue);
            }

            _logger.LogInformation("Lyrics offset {Offset} ms carried from App Settings to {Count} venue(s)", offset, venues.Count);
        }

        await _appSettings.RemoveRetiredAsync(Section, Key);
    }
}
