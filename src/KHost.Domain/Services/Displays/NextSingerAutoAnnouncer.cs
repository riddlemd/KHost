using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.Displays;

/// <summary>Puts who is up on the screens by itself, when the venue asks for it
/// (<see cref="Venue.VenueSettings.AutoAnnounceNextSinger"/>): <see cref="Wait"/> after a singer's song
/// ends, or after the ads that follow it.</summary>
/// <remarks>Armed only by a singer's song ending, and used once per song. It waits for the room to be quiet
/// (no song loaded and no ad, an audio-only ad included) for the whole <see cref="Wait"/>, so an ad that
/// takes the gap is waited out and the next song started early puts nothing up. A card the host already
/// put up is left alone. The venue's setting is read when the wait is up, so turning it on or off mid-gap
/// counts. Goes through <see cref="INextSingerCardService.AnnounceAsync"/>, the host's own button.</remarks>
public sealed class NextSingerAutoAnnouncer : IStartsWithTheHost, IDisposable
{
    /// <summary>How long the room must be quiet after a song (or its ads) before the card goes up.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly ILogger<NextSingerAutoAnnouncer> _logger;
    private readonly IVenuesService _venues;
    private readonly INextSingerCardService _card;
    private readonly TimeProvider _time;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly Lock _gate = new();

    // Resolved on use: playback is built from the display providers, which reach the card service.
    private readonly IServiceProvider _services;
    private IPlaybackService? Playback => _services.GetService<IPlaybackService>();

    private Performance? _lastPerformance;
    private bool _armed;
    private ITimer? _timer;
    private Task _firing = Task.CompletedTask;

    public NextSingerAutoAnnouncer(
        ILogger<NextSingerAutoAnnouncer> logger,
        IMessageBroker broker,
        IVenuesService venues,
        INextSingerCardService card,
        IServiceProvider services,
        TimeProvider time)
    {
        _logger = logger;
        _venues = venues;
        _card = card;
        _services = services;
        _time = time;

        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => OnPlaybackChanged()));
    }

    private void OnPlaybackChanged()
    {
        if (Playback is not { } playback)
            return;

        var performance = playback.CurrentPerformance;
        var quiet = performance is null && !playback.IsPlayingAd;

        lock (_gate)
        {
            // A singer's song just ended: the gap after it is what this waits on.
            if (_lastPerformance is not null && performance is null)
                _armed = true;

            // A song is on again (the next one, started early): this gap is over.
            if (performance is not null)
                _armed = false;

            _lastPerformance = performance;

            if (_armed && quiet)
            {
                // Already counting: another PlaybackChanged in the quiet gap must not restart the wait.
                _timer ??= _time.CreateTimer(_ => Fire(), null, Wait, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    private void Fire()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;

            if (!_armed)
                return;

            _armed = false;
            _firing = AnnounceSafelyAsync();
        }
    }

    private async Task AnnounceSafelyAsync()
    {
        try
        {
            if (_card.IsAnnounced)
                return;

            if (await _venues.ReadSelectedVenueAsync() is not { Settings.AutoAnnounceNextSinger: true })
                return;

            // Checked once more: a song may have been loaded in the moment the wait ran out.
            if (Playback is { } playback && (playback.CurrentPerformance is not null || playback.IsPlayingAd))
                return;

            if (await _card.AnnounceAsync())
                _logger.LogInformation("Put who is up on the screens by itself, {Seconds} s after the song", Wait.TotalSeconds);
        }
        catch (Exception ex)
        {
            // Never fatal: the host can always press the button themselves.
            _logger.LogWarning(ex, "Could not put who is up on the screens by itself");
        }
    }

    /// <summary>Completes once any announcement the wait started has finished.</summary>
    internal Task SettledAsync()
    {
        lock (_gate) return _firing;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();

        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
