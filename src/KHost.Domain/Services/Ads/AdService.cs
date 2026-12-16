using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using KHost.Common.Media;

namespace KHost.Domain.Services.Ads;

public class AdService : BaseService, IAdService, IDisposable
{
    public sealed class ServiceOptions
    {
        public const string SectionName = "Ads";

        /// <summary>How long a still with no voiceover runs, when neither entry nor media says.</summary>
        /// <remarks>A video ad ignores this and runs its own length.</remarks>
        public TimeSpan DefaultDuration { get; set; } = TimeSpan.FromSeconds(10);
    }

    // Two locks, so playback can call back in while an ad starts. _lock guards the counters and is
    // never held across playback; _starting lets one ad start at a time (the pick, then PlayAdAsync).
    // Playback may end a song inside PlayAdAsync and wait for the gap's handler, and asks the
    // forecast on its own clock: neither may wait on _starting, or each waits for the other forever.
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

            // Never waited for: an ad already starting may be the very call that is waiting for
            // this gap (playback ended a song inside its PlayAdAsync). That ad fills the gap; if it
            // fails, the slot is still due and the next gap tries again.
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
    private async Task<bool> PlayFromAsync(Venue venue, MediaPool pool)
    {
        // Asked before choosing: choosing moves the playlist on, so a refusal after it would
        // silently skip an ad.
        if (_playback.CurrentPerformance is not null)
        {
            Logger.LogInformation("No ad played: a song is loaded");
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

        var ad = await ComposeAsync(entry);

        if (ad is null)
        {
            Logger.LogWarning("No ad played: entry {EntryId} could not be resolved", entry.Id);
            return false;
        }

        // Counters move only on an ad that actually reached the screen. A refusal (no screen, a
        // broken file) leaves it due so the next gap tries again rather than skipping the slot.
        if (!await _playback.PlayAdAsync(ad))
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

    /// <summary>Turns a playlist line into what reaches the room; null when nothing resolves.</summary>
    internal async Task<AdPlayback?> ComposeAsync(MediaPoolEntry entry)
    {
        var visual = entry.MediaId is { } visualId ? await _media.ReadAsync(visualId) : null;
        var audio = entry.AudioMediaId is { } audioId ? await _media.ReadAsync(audioId) : null;

        if (visual is null && audio is null)
            return null;

        var audioStart = entry.AudioStart ?? TimeSpan.Zero;
        var duration = entry.Duration ?? ResolveDuration(visual, audio, audioStart);

        if (duration is not { } length || length <= TimeSpan.Zero)
            return null;

        return new AdPlayback
        {
            Visual = visual,
            Audio = audio,
            AudioStart = audioStart,
            Duration = length,
        };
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
