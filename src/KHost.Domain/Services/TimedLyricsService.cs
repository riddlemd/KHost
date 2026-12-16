using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services;

/// <summary>A song's timing as its provider wrote it, for work done against the song's audio.
/// Host-only: not a plugin contract.</summary>
public interface ISongTiming
{
    /// <summary>The owning provider's timing with no host adjustment (no venue offset or colors, no
    /// lead-ins), so every time is where it sits in the audio. Null when nobody claims the file
    /// or its owner has no timing for it; throws when the owner fails to read it.</summary>
    Task<TimedLyrics?> GetTimingAsWrittenAsync(string filePath, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ITimedLyricsService"/>
/// <remarks>Also the one place <see cref="TimedLyricsSettingsChanged"/> is announced from: it owns
/// the adjustments, and hearing the options rather than the settings page catches a hand edit too.
/// The lyrics offset, color-blind friendly lyrics and the word filter are the selected venue's, so a
/// <see cref="SelectedVenueChanged"/> that moved any of them is announced the same way; one that did not
/// says nothing, since most venue saves move no word.</remarks>
public sealed class TimedLyricsService : ITimedLyricsService, ISongTiming, IStartsWithTheHost, IDisposable
{
    /// <summary>A save can surface as several reloads, the file read part-written between them,
    /// and each is a step towards one set of values rather than a change of its own.</summary>
    private static readonly TimeSpan DefaultSettle = TimeSpan.FromMilliseconds(100);

    private readonly ILogger<TimedLyricsService> _logger;
    private readonly IReadOnlyList<ITimedLyricsProvider> _providers;
    private readonly IOptionsMonitor<PlaybackService.ServiceOptions> _options;
    private readonly IMessageBroker _broker;
    private readonly IVenuesService? _venues;
    private readonly IDisposable? _optionsSubscription;
    private readonly IDisposable? _venueSubscription;
    private readonly ITimer _settleTimer;
    private readonly TimeSpan _settle;
    private readonly Lock _gate = new();

    // What the words were last adjusted by, so a save that moved something else says nothing.
    private Adjustments _announced;

    // What the selected venue last adjusted the words by, for the same reason; null until it has been read.
    private VenueAdjustments? _venueAdjustments;

    public TimedLyricsService(
        ILogger<TimedLyricsService> logger,
        IEnumerable<ITimedLyricsProvider> providers,
        IOptionsMonitor<PlaybackService.ServiceOptions> options,
        IMessageBroker broker,
        TimeSpan? settle = null,
        IVenuesService? venues = null,
        TimeProvider? time = null)
    {
        _venues = venues;
        _logger = logger;
        _providers = [.. providers];
        _options = options;
        _broker = broker;
        _settle = settle ?? DefaultSettle;
        _announced = Adjustments.Of(options.CurrentValue);
        _settleTimer = (time ?? TimeProvider.System).CreateTimer(
            _ => AnnounceIfMoved(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _optionsSubscription = options.OnChange((_, _) => _settleTimer.Change(_settle, Timeout.InfiniteTimeSpan));

        if (venues is not null)
        {
            _venueSubscription = broker.Subscribe<SelectedVenueChanged>((_, _) => AfterVenueChangeAsync(announce: true));

            // What the room has now, so the first change after startup is known to be one.
            _ = AfterVenueChangeAsync(announce: false);
        }
    }

    public async Task<TimedLyrics?> GetTimedLyricsAsync(string filePath, CancellationToken cancellationToken = default)
    {
        TimedLyrics? lyrics;
        try { lyrics = await GetTimingAsWrittenAsync(filePath, cancellationToken); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Answering null once it has claimed the file ends the search: nobody else can read a
            // container its owner could not.
            _logger.LogWarning(ex, "The lyric provider that owns '{FilePath}' could not read it", filePath);
            return null;
        }

        if (lyrics is null) return null;

        var venue = await SelectedVenueSettingsAsync(filePath);
        return Adjusted(InVenueColors(lyrics, venue, filePath), venue, filePath);
    }

    /// <remarks>Lets the owner's failure through, so a caller that remembers the answer can tell
    /// "no timing" from "could not read it just now".</remarks>
    public async Task<TimedLyrics?> GetTimingAsWrittenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        foreach (var provider in _providers)
        {
            bool claimed;

            // A provider that throws deciding is skipped rather than fatal: the next one may own
            // the file, and a song must still load when a plugin is having a bad day.
            try { claimed = provider.CanProvide(filePath); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A lyric provider failed deciding whether it owns '{FilePath}'", filePath);
                continue;
            }

            if (claimed) return await provider.GetTimedLyricsAsync(filePath, cancellationToken);
        }

        return null;
    }

    /// <summary>The selected venue's settings as stored now; null when none is selected, or it could
    /// not be read, which costs the song its venue colors and offset rather than its words.</summary>
    private async Task<Venue.VenueSettings?> SelectedVenueSettingsAsync(string filePath)
    {
        if (_venues is null) return null;

        try
        {
            return (await _venues.ReadSelectedVenueAsync())?.Settings;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Showing the lyrics of '{FilePath}' in the song's own colors and timing: the venue could not be read", filePath);
            return null;
        }
    }

    /// <summary>The words the timing leaves uncolored, in the selected venue's colors.</summary>
    private TimedLyrics InVenueColors(TimedLyrics lyrics, Venue.VenueSettings? settings, string filePath)
    {
        if (settings is null) return lyrics;

        try
        {
            var colors = settings.ResolveScreenColors();
            return VenueLyricColors.FillUnset(lyrics,
                VenueLyricColors.FromHex(colors.LyricsSung),
                VenueLyricColors.FromHex(colors.LyricsUnsung),
                VenueLyricColors.FromHex(colors.LyricsOutline));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Showing the lyrics of '{FilePath}' in the song's own colors: the venue's could not be applied", filePath);
            return lyrics;
        }
    }

    /// <summary>Adjusted here, the one door both the screen and the burn-in read through, so they agree.</summary>
    private TimedLyrics Adjusted(TimedLyrics lyrics, Venue.VenueSettings? settings, string filePath)
    {
        var options = _options.CurrentValue;
        var venue = VenueAdjustments.Of(settings);

        // First: it changes only words, and the adjustments below go by the words left.
        if (settings is { LyricWordFilterEnabled: true })
            lyrics = AdjustedOrAsIs(lyrics, l => LyricWordFilter.Apply(l, LyricWordFilter.WordsOf(settings)), "replacing words", filePath);

        if (venue.ColorBlind)
            lyrics = AdjustedOrAsIs(lyrics, ColorBlindSafeLyrics.Separate, "separating its colors", filePath);

        if (options.DynamicLeadIns)
            lyrics = AdjustedOrAsIs(lyrics, l => LeadInGenerator.AddMissing(l, options.DynamicLeadInPauseSeconds), "adding lead-ins", filePath);

        // Last, so lead-ins added above move with the words they lead into.
        if (venue.OffsetMilliseconds is not 0 and var offset)
            lyrics = AdjustedOrAsIs(lyrics, l => LyricsOffset.Shift(l, offset / 1000.0), "offsetting its timing", filePath);

        return lyrics;
    }

    // A failed adjustment costs only itself: a song must never lose its words over an optional nicety.
    private TimedLyrics AdjustedOrAsIs(TimedLyrics lyrics, Func<TimedLyrics, TimedLyrics> adjust, string what, string filePath)
    {
        try { return adjust(lyrics); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Showing the lyrics of '{FilePath}' as supplied: {What} failed", filePath, what);
            return lyrics;
        }
    }

    private void AnnounceIfMoved()
    {
        var now = Adjustments.Of(_options.CurrentValue);

        lock (_gate)
        {
            if (now == _announced) return;
            _announced = now;
        }

        _broker.Announce(new TimedLyricsSettingsChanged());
    }

    /// <summary>Takes what the selected venue adjusts the words by as stored now, and says so when
    /// that moved them.</summary>
    /// <remarks>Never throws: a venue that cannot be read is left for the next change to settle.</remarks>
    private async Task AfterVenueChangeAsync(bool announce)
    {
        VenueAdjustments now;
        try
        {
            now = VenueAdjustments.Of((await _venues!.ReadSelectedVenueAsync())?.Settings);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The selected venue could not be read to see whether its lyric adjustments moved");
            return;
        }

        lock (_gate)
        {
            var was = _venueAdjustments;
            _venueAdjustments = now;

            // Unknown before now is no move: nothing was adjusted by a value never read.
            if (!announce || was is null || was == now) return;
        }

        _broker.Announce(new TimedLyricsSettingsChanged());
    }

    public void Dispose()
    {
        _venueSubscription?.Dispose();
        _optionsSubscription?.Dispose();
        _settleTimer.Dispose();
    }

    /// <summary>Everything <see cref="Adjusted"/> reads from the options, compared as one value.</summary>
    private readonly record struct Adjustments(bool LeadIns, int LeadInPauseSeconds)
    {
        // The pause only matters while lead-ins are on; moving it with them off changes no word.
        public static Adjustments Of(PlaybackService.ServiceOptions options) => new(
            options.DynamicLeadIns,
            options.DynamicLeadIns ? options.DynamicLeadInPauseSeconds : 0);
    }

    /// <summary>Everything <see cref="Adjusted"/> reads from the selected venue, compared as one value;
    /// none (no venue, or one that could not be read) adjusts nothing.</summary>
    /// <param name="WordFilter">The words replaced, as one string, or empty while the filter is off:
    /// editing the list with the filter off changes no word.</param>
    private readonly record struct VenueAdjustments(int OffsetMilliseconds, bool ColorBlind, string WordFilter)
    {
        // Past the limit either way is the limit, so the words do not move further.
        public static VenueAdjustments Of(Venue.VenueSettings? settings) => new(
            LyricsOffset.ClampMilliseconds(settings?.LyricsOffsetMilliseconds ?? 0),
            settings?.ColorBlindFriendlyLyrics == true,
            settings is { LyricWordFilterEnabled: true }
                ? string.Join('\n', LyricWordFilter.WordsOf(settings).Select(w => $"{w.Word}\u001f{w.Replacement}"))
                : "");
    }
}
