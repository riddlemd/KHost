using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.Displays;

/// <summary>Names who is up, on the screens, when a host presses the button, and takes the card down
/// when they press it again.</summary>
/// <remarks>Host triggered, unlike the marquee and the break music card, which follow state. The card
/// is handed to every display as a request, since drawing it is the display's business; what is kept
/// here is only whether it is up, so the console can offer to take it down.</remarks>
public sealed class NextSingerCardService : BaseService, INextSingerCardService, IDisposable
{
    private readonly IMessageBroker _broker;
    private readonly IUpNextService _upNext;
    private readonly IPlaybackService _playback;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly Lock _gate = new();

    private bool _isAnnounced;

    // What was on when the card went up. The screen drops the card when a song (or video) loads or an
    // ad still takes over; the venue's picture coming back between songs is drawn under it.
    private PlaybackProgram? _announcedOver;

    public NextSingerCardService(
        ILogger<NextSingerCardService> logger,
        IMessageBroker broker,
        IUpNextService upNext,
        IPlaybackService playback)
        : base(logger)
    {
        _broker = broker;
        _upNext = upNext;
        _playback = playback;

        // A pause or a seek is PlaybackChanged too, and leaves the card alone. So does a song ending:
        // the card names who is next between songs, and a host often announces in the outro.
        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => OnProgramMoved(_playback.CurrentProgram)));
    }

    private void OnProgramMoved(PlaybackProgram program)
    {
        lock (_gate)
        {
            // Now between songs: whatever starts next takes the screen, the same song again included.
            if (_isAnnounced && program is PlaybackProgram.Idle)
            {
                _announcedOver = program;
                return;
            }
        }

        ClearIf(announcedOver => !Equals(program, announcedOver));
    }

    public bool IsAnnounced
    {
        get { lock (_gate) return _isAnnounced; }
    }

    /// <remarks>The first of the up-next list, so the card names exactly who and what the marquee
    /// does: the singer at the microphone skipped, their first queued song, trimmed, and no artist
    /// promised without a title.</remarks>
    public async Task<NextSingerCard?> BuildAsync(CancellationToken cancellationToken = default)
    {
        if ((await _upNext.ReadAsync(1, cancellationToken)).FirstOrDefault() is not { } next)
            return null;

        return new NextSingerCard { Singer = next.Singer, Song = next.Title, Artist = next.Artist };
    }

    public async Task<bool> AnnounceAsync(CancellationToken cancellationToken = default)
    {
        if (await BuildAsync(cancellationToken) is not { } card)
            return false;

        // Set before the publish, so a console redrawing on the announcement reads the card as up.
        lock (_gate)
        {
            _isAnnounced = true;
            _announcedOver = _playback.CurrentProgram;
        }

        // Awaited, so the button settles once the display has been handed the card; a display
        // that fails to draw it logs and is skipped by the broker, never taking the show down.
        await _broker.PublishAsync(new NextSingerAnnounced(card), cancellationToken);
        return true;
    }

    public async Task WithdrawAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_isAnnounced) return;

            _isAnnounced = false;
            _announcedOver = null;
        }

        await _broker.PublishAsync(new NextSingerWithdrawn(), cancellationToken);
    }

    public void Dispose() => _subscriptions.Dispose();

    /// <summary>Marks the card down when the screen has already drawn over it, and says so.</summary>
    private void ClearIf(Func<PlaybackProgram?, bool> drawnOver)
    {
        lock (_gate)
        {
            if (!_isAnnounced || !drawnOver(_announcedOver)) return;

            _isAnnounced = false;
            _announcedOver = null;
        }

        // Announced, not awaited: this runs inside another message's delivery.
        _broker.Announce(new NextSingerWithdrawn());
    }
}
