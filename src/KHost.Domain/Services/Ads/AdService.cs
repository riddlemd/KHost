using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using KHost.Common.Media;
using KHost.Domain.Services.MediaPools;
using KHost.Domain.Services.Playback;

namespace KHost.Domain.Services.Ads;

public class AdService : BaseService, IAdService, IDisposable
{
    /// <summary>Picks allowed per playlist line before a press gives up on a playlist whose lines
    /// cannot all be reached (a weight of 0, or chance never choosing one).</summary>
    internal const int PicksPerLine = 8;

    public sealed class ServiceOptions
    {
        public const string SectionName = "Ads";

        /// <summary>How long a still with no voiceover runs, when neither entry nor media says.</summary>
        /// <remarks>A video ad ignores this and runs its own length.</remarks>
        public TimeSpan DefaultDuration { get; set; } = TimeSpan.FromSeconds(10);
    }

    // Two locks, so playback can call back in while an ad starts. _lock guards the counters and is
    // never held across playback; _starting lets one ad start at a time (the pick, then PlayAdAsync,
    // which may wait its turn behind a song's load). Neither callback from playback waits on
    // _starting: a load holding that turn may be waiting for the forecast's answer (the bed coming in
    // under the last song), so waiting would deadlock with an ad start waiting for the load; the gap's
    // handler runs inside a song's end, which it would hold up (and the bed with it) behind that ad.
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly SubscriptionSet _subscriptions = new();
    private readonly IMessageBroker _broker;
    private readonly IPlaybackService _playback;
    private readonly IMediaPoolService _pools;
    private readonly IMediaService _media;
    private readonly IVenuesService _venues;
    private readonly IPerformanceService _performances;
    private readonly TimeProvider _time;
    private readonly IOptionsMonitor<ServiceOptions> _options;

    public AdService(
        ILogger<AdService> logger,
        IPlaybackService playback,
        IMediaPoolService pools,
        IMediaService media,
        IVenuesService venues,
        IPerformanceService performances,
        TimeProvider time,
        IOptionsMonitor<ServiceOptions> options,
        IMessageBroker broker,
        AdGapForecast? forecast = null)
        : base(logger)
    {
        _broker = broker;
        _playback = playback;
        _pools = pools;
        _media = media;
        _venues = venues;
        _performances = performances;
        _time = time;

        // Kept as the monitor, read per ad: App Settings says the default takes effect on save.
        _options = options;

        _playback.PerformanceEnded += OnPerformanceEnded;
        forecast?.AnswerWith(IsDueAfterSongAsync);

        // A venue's ad playlist can be chosen mid-shift; without this the play button stays hidden until
        // a song ends, which is the one moment a host is not looking for it.
        _subscriptions.Add(broker.Subscribe<SelectedVenueChanged>((_, _) => RefreshConfiguredAsync()));

        // Deleting the venue's playlist would otherwise leave the button up, offering an ad that
        // can only be refused.
        _subscriptions.Add(broker.Subscribe<MediaPoolsChanged>((_, _) => RefreshConfiguredAsync()));
    }

    public bool IsConfigured { get; private set; }
    public int PerformancesSinceLastAd { get; private set; }
    public DateTimeOffset? LastAdAtUtc { get; private set; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        IsConfigured = await ReadIsConfiguredAsync();

        // Stamped at startup so every-N-minutes counts from opening rather than firing an ad into
        // the first gap of the night.
        LastAdAtUtc = _time.GetUtcNow();

        _broker.Announce(new AdsChanged());
    }

    public async Task<bool> PlayNowAsync(CancellationToken cancellationToken = default)
    {
        // Waits its turn: a second press while an ad starts plays after it, as before.
        await _starting.WaitAsync(cancellationToken);
        try
        {
            var (venue, pool) = await ReadActiveAsync();

            if (venue is null || pool is null)
            {
                Logger.LogInformation("No ad played: the venue has no ad playlist chosen");
                return false;
            }

            return await PlayFromAsync(venue, pool);
        }
        finally
        {
            _starting.Release();
        }
    }

    public void Dispose()
    {
        _playback.PerformanceEnded -= OnPerformanceEnded;
        _subscriptions.Dispose();
        _lock.Dispose();
        _starting.Dispose();

        GC.SuppressFinalize(this);
    }

    // Registered as the gap's work rather than awaited here: the event is void, and playback holds
    // break music down until whatever fills the gap has started.
    private void OnPerformanceEnded(object? sender, PerformanceEndedEventArgs e)
        => e.Fill(HandlePerformanceEndedAsync());

    internal async Task HandlePerformanceEndedAsync()
    {
        try
        {
            var (venue, pool, due) = await CountTheGapAsync();

            if (venue is null || pool is null || !due)
                return;

            // Never waited for: this runs inside the song's end, and an ad already starting may be
            // waiting its turn behind a load. That ad fills the gap; if it fails, the slot is still
            // due and the next gap tries again.
            if (!await _starting.WaitAsync(TimeSpan.Zero))
            {
                Logger.LogInformation("No ad played after the performance: another ad is starting");
                _broker.Announce(new AdsChanged());
                return;
            }

            try
            {
                await PlayFromAsync(venue, pool);
            }
            finally
            {
                _starting.Release();
            }
        }
        catch (Exception ex)
        {
            // Never fatal: a broken ad must not stop the queue moving on to the next singer.
            Logger.LogError(ex, "Failed to play an ad after a performance");
        }
    }

    /// <summary>Counts the song that just ended; says whether its gap takes an ad.</summary>
    private async Task<(Venue? Venue, MediaPool? Pool, bool Due)> CountTheGapAsync()
    {
        await _lock.WaitAsync();
        try
        {
            PerformancesSinceLastAd++;

            var (venue, pool) = await ReadActiveAsync();

            if (venue is null || pool is null)
            {
                IsConfigured = false;
                _broker.Announce(new AdsChanged());
                return (venue, pool, false);
            }

            IsConfigured = true;

            if (!await IsDueAsync(pool))
            {
                _broker.Announce(new AdsChanged());
                return (venue, pool, false);
            }

            return (venue, pool, true);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Whether the gap after the song now ending will take an ad, asked as it starts to end.</summary>
    /// <remarks>The same rules as <see cref="IsDueAsync"/>, read as they will stand once the song is
    /// over: it counts as sung, and it leaves the queue. Moves nothing.</remarks>
    internal async Task<bool> IsDueAfterSongAsync(Guid? endingPerformanceId)
    {
        await _lock.WaitAsync();
        try
        {
            var (venue, pool) = await ReadActiveAsync();
            if (venue is null || pool is null)
                return false;

            return pool.AdTrigger switch
            {
                AdTriggerMode.EveryNPerformances => PerformancesSinceLastAd + 1 >= Interval(pool),
                AdTriggerMode.EveryNMinutes => await IsDueAsync(pool),
                AdTriggerMode.OnIdle => (await _performances.ReadQueuedAsync()).All(p => p.Id == endingPerformanceId),
                _ => false,
            };
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<bool> IsDueAsync(MediaPool pool) => pool.AdTrigger switch
    {
        AdTriggerMode.EveryNPerformances => PerformancesSinceLastAd >= Interval(pool),
        AdTriggerMode.EveryNMinutes => LastAdAtUtc is null
            || _time.GetUtcNow() - LastAdAtUtc.Value >= TimeSpan.FromMinutes(Interval(pool)),

        // Songs, not singers: a singer whose last song just ended stays in the queue, so an empty
        // singer list almost never happens in the gap this runs in.
        AdTriggerMode.OnIdle => (await _performances.ReadQueuedAsync()).Count == 0,

        _ => false,
    };

    // A hand-edited zero would fire an ad after every single song, or on every tick of the clock.
    private static int Interval(MediaPool pool) => Math.Max(pool.AdTriggerInterval, 1);

    /// <summary>Announced only on a change, so switching venues does not redraw for nothing.</summary>
    private async Task RefreshConfiguredAsync()
    {
        try
        {
            var configured = await ReadIsConfiguredAsync();

            if (configured == IsConfigured)
                return;

            IsConfigured = configured;

            _broker.Announce(new AdsChanged());
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not work out whether this venue has ads set up");
        }
    }

    /// <summary>Whether an ad could actually play: a resolved playlist, not merely an id.</summary>
    private async Task<bool> ReadIsConfiguredAsync() => (await ReadActiveAsync()).Pool is not null;

    private async Task<(Venue? Venue, MediaPool? Pool)> ReadActiveAsync()
    {
        var venue = await _venues.ReadSelectedVenueAsync();

        if (venue?.Settings.AdPoolId is not { } poolId)
            return (venue, null);

        return (venue, await _pools.ReadWithEntriesAsync(poolId));
    }

    /// <summary>Caller holds <see cref="_starting"/>; <see cref="_lock"/> is not held across playback.</summary>
    /// <remarks>A line that cannot play (its media gone or not Ready, nothing left to run, a file
    /// that will not open) does not cost the slot: the next line is tried, until every line of the
    /// playlist (nested ones included) has had its turn. A shuffled pick can hand back a line already
    /// tried, so that is not the end on its own; a fixed number of picks per line ends it whatever
    /// the pick does. A refusal that is not about the line (a song loaded or loading, no screen) is
    /// never retried: every other line would be refused the same way, and the playlist would move on
    /// for nothing.</remarks>
    private async Task<bool> PlayFromAsync(Venue venue, MediaPool pool)
    {
        var lines = await CountLinesAsync(venue, pool);
        var allowedPicks = PicksPerLine * Math.Max(lines, 1);
        var tried = new HashSet<Guid>();

        for (var picks = 0; ; picks++)
        {
            // Every line has had its turn, or the pick keeps missing the ones that have not.
            if ((tried.Count > 0 && tried.Count >= lines) || picks >= allowedPicks)
            {
                Logger.LogWarning("No ad played: nothing in playlist {PoolId} could play ({Tried} of {Lines} lines tried in {Picks} picks)",
                    pool.Id, tried.Count, lines, picks);
                return false;
            }

            // Asked before choosing, and again before each next line: choosing moves the playlist
            // on, so a refusal after it would silently skip an ad.
            if (_playback.CurrentPerformance is not null)
            {
                Logger.LogInformation("No ad played: a song is loaded");
                return false;
            }

            // Its twin: playback refuses for the whole load, and the load names its song only partway.
            if (_playback is ISongLoading { SongIsLoading: true })
            {
                Logger.LogInformation("No ad played: a song is loading");
                return false;
            }

            if (!await _playback.HasConnectedScreenAsync())
            {
                Logger.LogInformation("No ad played: no screen is connected");
                return false;
            }

            var entry = await _pools.SelectNextAsync(pool.Id, venue.Id);

            if (entry is null)
            {
                Logger.LogInformation("No ad played: playlist {PoolId} holds nothing playable", pool.Id);
                return false;
            }

            // Already tried and passed over this press: chance handed it back, so pick again.
            if (!tried.Add(entry.Id))
                continue;

            var (ad, unplayable) = await ResolveAsync(entry);

            if (ad is null)
            {
                Logger.LogWarning("Ad line {EntryId} skipped: {Reason}", entry.Id, unplayable);
                continue;
            }

            bool played;
            try
            {
                played = await _playback.PlayAdAsync(ad);
            }
            catch (Exception ex) when (IsAboutTheLine(ex))
            {
                // Playback has put itself back (the bed, the main channel) before throwing.
                Logger.LogWarning(ex, "Ad line {EntryId} skipped: '{Title}' would not open", entry.Id, ad.Visual?.Title ?? ad.Audio?.Title);
                continue;
            }

            // Counters move only on an ad that actually reached the screen. A refusal leaves it due
            // so the next gap tries again rather than skipping the slot. What is left to refuse
            // once the line itself checked out is not about the line.
            if (!played)
                return false;

            await _lock.WaitAsync();
            try
            {
                PerformancesSinceLastAd = 0;
                LastAdAtUtc = _time.GetUtcNow();
            }
            finally
            {
                _lock.Release();
            }

            Logger.LogInformation("Ad playing from playlist {PoolId}", pool.Id);

            _broker.Announce(new AdsChanged());

            return true;
        }
    }

    /// <summary>How many lines the pick can hand back: the playlist's own, and those of the
    /// playlists it nests, each counted once.</summary>
    private async Task<int> CountLinesAsync(Venue venue, MediaPool pool)
    {
        // The nested playlists are read only when there are some, as the pick reads them.
        if (!pool.Entries.Any(e => e.IsPool))
            return MediaPoolSelector.CountLines(pool, new Dictionary<Guid, MediaPool>());

        var pools = await _pools.ReadAllWithEntriesAsync(pool.Purpose, venue.Id);
        var byId = pools.ToDictionary(p => p.Id);
        byId[pool.Id] = pool;

        return MediaPoolSelector.CountLines(pool, byId);
    }

    /// <summary>A failure to open the line's own file. The video path wraps its encode's failure as
    /// KH-STREAM-OPEN; a voiceover's open throws whatever the stream threw. Any other KHostException
    /// (ffmpeg missing, the screen's load timing out) is not about the line and goes to the host.</summary>
    /// <remarks>Nor is anything that ran out of time, such as a render past its deadline (KH-STREAM-OPEN
    /// carrying the timeout): that says the machine or the encoder is stuck, and each next video would
    /// wait its own minute in the same gap.</remarks>
    private static bool IsAboutTheLine(Exception ex) => ex switch
    {
        OperationCanceledException or TimeoutException => false,
        KHostException { InnerException: TimeoutException } => false,
        KHostException k => k.ReferenceCode == "KH-STREAM-OPEN",
        _ => true,
    };

    /// <summary>Turns a playlist line into what reaches the room; null when nothing resolves.</summary>
    /// <remarks>Test seam: production goes through <see cref="ResolveAsync"/>, which also checks what playback refuses.</remarks>
    internal async Task<AdPlayback?> ComposeAsync(MediaPoolEntry entry) => (await ComposeWithReasonAsync(entry)).Ad;

    /// <summary>The line composed and checked as playback will check it; else why it cannot play.</summary>
    private async Task<(AdPlayback? Ad, string? Unplayable)> ResolveAsync(MediaPoolEntry entry)
    {
        var (ad, unplayable) = await ComposeWithReasonAsync(entry);

        if (ad is null)
            return (null, unplayable);

        // Playback refuses media that is not Ready; asked here so that refusal is told apart from
        // one about the moment (a song loaded, no screen), which must not move on to the next line.
        if (ad.Visual is { Status: not MediaStatus.Ready } visual)
            return (null, $"'{visual.Title}' is {visual.Status}, not Ready");

        if (ad.Audio is { Status: not MediaStatus.Ready } audio)
            return (null, $"'{audio.Title}' is {audio.Status}, not Ready");

        return (ad, null);
    }

    private async Task<(AdPlayback? Ad, string? Unplayable)> ComposeWithReasonAsync(MediaPoolEntry entry)
    {
        var visual = entry.MediaId is { } visualId ? await _media.ReadAsync(visualId) : null;
        var audio = entry.AudioMediaId is { } audioId ? await _media.ReadAsync(audioId) : null;

        if (visual is null && audio is null)
            return (null, "its media is no longer in the library");

        var audioStart = entry.AudioStart ?? TimeSpan.Zero;

        // Checked whatever the line's own duration says: the stream would open past the end.
        if (audio?.Duration is { } clip && audioStart >= clip)
            return (null, $"its sound starts at {audioStart}, past the end of '{audio.Title}' ({clip})");

        // A zero on the line is no length at all, as playback reads it.
        var duration = entry.Duration is { } own && own > TimeSpan.Zero ? own : ResolveDuration(visual, audio, audioStart);

        var ad = new AdPlayback
        {
            Visual = visual,
            Audio = audio,
            AudioStart = audioStart,
            Duration = duration ?? TimeSpan.Zero,
        };

        // Playback's own rule, so a line passed over here is exactly one playback would refuse.
        if (AdChannels.RunsFor(ad) <= TimeSpan.Zero)
            return (null, "it has no length to run for");

        return (ad, null);
    }

    /// <summary>What the entry runs for when unset: video for itself, still with voice for clip.</summary>
    /// <remarks>A still's own imported duration is not read: it would outrank the default.</remarks>
    private TimeSpan? ResolveDuration(Media? visual, Media? audio, TimeSpan audioStart)
    {
        if (visual is not null && !MediaFormats.IsImage(visual.Format))
            return visual.Duration;

        if (audio?.Duration is { } audioLength)
            return audioLength - audioStart;

        return _options.CurrentValue.DefaultDuration;
    }
}
