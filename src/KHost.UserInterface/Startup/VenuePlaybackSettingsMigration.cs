using System.Globalization;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Chronography;
using KHost.Common.Media;
using KHost.Domain.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Playback;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Startup;

// MIGRATION: App Settings keys (Show, Playback, Console, Search, BreakMusic: the Moved list) -> per-venue settings;
//   remove when no supported update path starts before 2.7.0 (the last keys, the lyric settings, moved in 2.7.0); drop its call in HostInitialization
/// <summary>Gives every venue the App Settings that moved to the venue ("Night ends at", the lyrics
/// offset, stop fade, stop after the last lyric, the break music fade, default backing vocals volume,
/// color-blind friendly lyrics; the whole Lyrics panel: lead-in grace, dynamic lead-ins and their
/// pause, and showing the offset on Now Playing; the whole Hosting Dashboard panel: song controls,
/// estimate rounding, the singer changeover modifier and the default search mode), as App Settings
/// held them, so an install from before the move sounds, looks and works as it always did.</summary>
/// <remarks>Runs after the venue is restored and before anything counts a night. Once only: each old key is taken out of App Settings
/// when every venue has its value, so a venue's own later choice is never written over; a venue that
/// will not save leaves every key for the next start. A value equal to what a venue that never chose
/// already gets, or one that could not be read, is dropped without touching a venue.</remarks>
internal sealed class VenuePlaybackSettingsMigration
{
    private const string ShowSection = "Show";
    private const string PlaybackSection = "Playback";
    private const string ConsoleSection = "Console";
    private const string SearchSection = "Search";
    private const string BreakMusicSection = "BreakMusic";

    /// <summary>Each moved key, by its App Settings section, and how its saved text becomes a change to
    /// a venue's settings (null when the venue already does what it said).</summary>
    private static readonly IReadOnlyList<(string Section, string Key, Func<string, Action<Venue.VenueSettings>?> Read)> Moved =
    [
        (ShowSection, "NightEndsAt", ReadNightEndsAt),
        (PlaybackSection, "LyricsOffsetMilliseconds", ReadLyricsOffset),
        (PlaybackSection, "StopFadeDuration", ReadStopFade),
        (PlaybackSection, "OutroStopSeconds", ReadOutroStop),
        (PlaybackSection, "OutroStopLastSeconds", ReadOutroStopLast),
        (PlaybackSection, "DefaultBackingVolume", ReadDefaultBacking),
        (PlaybackSection, "ColorBlindFriendlyLyrics", ReadColorBlind),
        (PlaybackSection, "LeadInGraceSeconds", ReadLeadInGrace),
        (PlaybackSection, "DynamicLeadIns", ReadDynamicLeadIns),
        (PlaybackSection, "DynamicLeadInPauseSeconds", ReadDynamicLeadInPause),
        (ConsoleSection, "ShowLyricsOffsetControl", ReadShowLyricsOffset),
        (ConsoleSection, "SongControlStyle", ReadSongControlStyle),
        (ConsoleSection, "EstimatedWaitRounding", ReadEstimatedWaitRounding),
        (ConsoleSection, "EstimatedWaitGapSeconds", ReadEstimatedWaitGap),
        (SearchSection, "DefaultMode", ReadDefaultSearchMode),
        (BreakMusicSection, "FadeDuration", ReadBreakMusicFade),
    ];

    private readonly AppSettingsService _appSettings;
    private readonly IVenuesService _venues;
    private readonly ILogger<VenuePlaybackSettingsMigration> _logger;

    public VenuePlaybackSettingsMigration(AppSettingsService appSettings, IVenuesService venues, ILogger<VenuePlaybackSettingsMigration> logger)
    {
        _appSettings = appSettings;
        _venues = venues;
        _logger = logger;
    }

    public async Task RunAsync()
    {
        var saved = Moved
            .Select(moved => (moved.Section, moved.Key, moved.Read, Text: _appSettings.ReadRetired(moved.Section, moved.Key)))
            .Where(moved => moved.Text is not null)
            .ToList();
        if (saved.Count == 0) return;

        var changes = saved
            .Select(moved => (Key: $"{moved.Section}:{moved.Key}", Apply: moved.Read(moved.Text!)))
            .Where(moved => moved.Apply is not null)
            .ToList();

        if (changes.Count > 0)
        {
            var venues = (await _venues.ReadAllAsync(pageSize: 0)).Items;
            foreach (var venue in venues)
            {
                foreach (var change in changes)
                    change.Apply!(venue.Settings);

                await _venues.UpdateAsync(venue);
            }

            _logger.LogInformation("{Settings} carried from App Settings to {Count} venue(s)",
                string.Join(", ", changes.Select(change => change.Key)), venues.Count);
        }

        // Last, so a venue that would not save leaves them for the next start.
        foreach (var moved in saved)
            await _appSettings.RemoveRetiredAsync(moved.Section, moved.Key);
    }

    // As the clock read it: 4:00 am, or a value naming no time (which read as 4:00 am), is what a venue
    // naming no cut-off already counts from.
    private static Action<Venue.VenueSettings>? ReadNightEndsAt(string saved)
    {
        var endsAt = ShowNightClock.ReadNightEndsAt(saved);
        return endsAt == ShowNight.DefaultEndsAt ? null : settings => settings.NightEndsAt = endsAt;
    }

    // As every song honored it: one past the limit was the limit; none, or a value naming no number
    // (which read as none), is what a venue already has.
    private static Action<Venue.VenueSettings>? ReadLyricsOffset(string saved)
    {
        var offset = int.TryParse(saved, out var milliseconds) ? LyricsOffset.ClampMilliseconds(milliseconds) : 0;
        return offset == 0 ? null : settings => settings.LyricsOffsetMilliseconds = offset;
    }

    // As the stop honored it: a time that reads, held within what is honored; below zero was no fade.
    private static Action<Venue.VenueSettings>? ReadStopFade(string saved)
    {
        if (!TimeSpan.TryParse(saved, CultureInfo.InvariantCulture, out var fade)) return null;

        var seconds = StopFade.Honored(fade.TotalSeconds);
        return seconds == StopFade.DefaultSeconds ? null : settings => settings.StopFadeSeconds = seconds;
    }

    // As App Settings read it: a whole number held to the choices; Off is what every venue already does.
    private static Action<Venue.VenueSettings>? ReadOutroStop(string saved)
    {
        if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) return null;

        var honored = Math.Clamp(seconds, 0, OutroStop.MaxSeconds);
        return honored == 0 ? null : settings => settings.OutroStopSeconds = honored;
    }

    // As the toggle read it: never Off; five is what every venue already turns back on.
    private static Action<Venue.VenueSettings>? ReadOutroStopLast(string saved)
    {
        if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) return null;

        var honored = Math.Clamp(seconds, 1, OutroStop.MaxSeconds);
        return honored == OutroStop.DefaultLastSeconds ? null : settings => settings.OutroStopLastSeconds = honored;
    }

    // As providers were handed it: a time that reads, never negative, held within what is honored.
    private static Action<Venue.VenueSettings>? ReadBreakMusicFade(string saved)
    {
        if (!TimeSpan.TryParse(saved, CultureInfo.InvariantCulture, out var fade)) return null;

        var seconds = BreakMusicFade.Honored(fade.TotalSeconds);
        return seconds == BreakMusicFade.DefaultSeconds ? null : settings => settings.BreakMusicFadeSeconds = seconds;
    }

    // As a load honored it: a whole number held to a fader's range.
    private static Action<Venue.VenueSettings>? ReadDefaultBacking(string saved)
    {
        if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)) return null;

        var honored = AudioLevels.ClampVolume(level);
        return honored == AudioMix.DefaultBackingVolume ? null : settings => settings.DefaultBackingVolume = honored;
    }

    // Only on is carried: off is what every venue already does.
    private static Action<Venue.VenueSettings>? ReadColorBlind(string saved)
        => bool.TryParse(saved, out var on) && on ? settings => settings.ColorBlindFriendlyLyrics = true : null;

    // As the screen honored it: a whole number held within off and ten seconds; off is what every
    // venue already does.
    private static Action<Venue.VenueSettings>? ReadLeadInGrace(string saved)
    {
        if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) return null;

        var honored = LeadInGrace.Honored(seconds);
        return honored == 0 ? null : settings => settings.LeadInGraceSeconds = honored;
    }

    // Only on is carried: off is what every venue already does.
    private static Action<Venue.VenueSettings>? ReadDynamicLeadIns(string saved)
        => bool.TryParse(saved, out var on) && on ? settings => settings.DynamicLeadIns = true : null;

    // A whole number held to the choices; three is what every venue already waits for. Kept with the
    // lead-ins off too, so turning them on at the venue brings back the pause chosen.
    private static Action<Venue.VenueSettings>? ReadDynamicLeadInPause(string saved)
    {
        if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) return null;

        var honored = LeadInPause.Honored(seconds);
        return honored == LeadInPause.DefaultSeconds ? null : settings => settings.DynamicLeadInPauseSeconds = honored;
    }

    // Only on is carried: off is what every venue already does.
    private static Action<Venue.VenueSettings>? ReadShowLyricsOffset(string saved)
        => bool.TryParse(saved, out var on) && on ? settings => settings.ShowLyricsOffsetControl = true : null;

    // As App Settings read it: a name in any case, or a number, which is kept even when it names no
    // style; anything else read as sliders.
    private static Action<Venue.VenueSettings>? ReadSongControlStyle(string saved)
        => Enum.TryParse<SongControlStyle>(saved, ignoreCase: true, out var style) && style != SongControlStyle.Sliders
            ? settings => settings.SongControlStyle = style
            : null;

    // As App Settings read it: a name in any case or a choice's number; anything naming no choice was Off.
    private static Action<Venue.VenueSettings>? ReadEstimatedWaitRounding(string saved)
        => Enum.TryParse<EstimatedWaitRounding>(saved, ignoreCase: true, out var rounding)
            && Enum.IsDefined(rounding) && rounding != EstimatedWaitRounding.Off
                ? settings => settings.EstimatedWaitRounding = rounding
                : null;

    // As App Settings honored it: a whole number, counted as the nearest choice; anything else was Off.
    private static Action<Venue.VenueSettings>? ReadEstimatedWaitGap(string saved)
    {
        if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) return null;

        var honored = EstimatedWaitGap.NearestChoice(seconds);
        return honored == 0 ? null : settings => settings.EstimatedWaitGapSeconds = honored;
    }

    // As App Settings read it: trimmed, blank read as Local, which is what every venue already does.
    private static Action<Venue.VenueSettings>? ReadDefaultSearchMode(string saved)
    {
        var mode = SearchModes.OrDefault(saved);
        return mode == SearchModes.Local ? null : settings => settings.DefaultSearchMode = mode;
    }
}
