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
/// here is whether it is up, so the console can offer to take it down, and what it says.
///
/// <para>While it is up it follows the queue: on <see cref="UpNextChanged"/> it is built again, and
/// sent again only when it reads differently (a reorder, a skip, a removal, another song). A queue
/// left with nobody to name takes it down.</para></remarks>
public sealed class NextSingerCardService : BaseService, INextSingerCardService, IDisposable
{
    private readonly IMessageBroker _broker;
    private readonly IUpNextService _upNext;
    private readonly IPlaybackService _playback;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly Lock _gate = new();

    private bool _isAnnounced;

    // What the screens were last handed, and a count of every change to the card, so a rebuild that
    // finishes after the host took the card down (or put up a new one) changes nothing.
    private NextSingerCard? _shown;
    private long _epoch;
    private Task _following = Task.CompletedTask;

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

        // Who is first may have moved: the card always names them.
        _subscriptions.Add(broker.Subscribe<UpNextChanged>(_ => OnUpNextChanged()));
    }

    private void OnUpNextChanged()
    {
        lock (_gate)
        {
            if (!_isAnnounced) return;

            // One after another, off this delivery: the rebuild reads the queue and publishes.
            var previous = _following;
            _following = Task.Run(async () =>
            {
                await previous;
                await FollowAsync();
            });
        }
    }

    private async Task FollowAsync()
    {
        try
        {
            long epoch;
            NextSingerCard? shown;
            lock (_gate)
            {
                if (!_isAnnounced) return;
                epoch = _epoch;
                shown = _shown;
            }

            var card = await BuildAsync();

            if (card is null)
            {
                lock (_gate)
                {
                    if (!_isAnnounced || _epoch != epoch) return;
                    MarkDown();
                }

                Logger.LogInformation("Next singer card taken down: nobody is left in the queue");
                await _broker.PublishAsync(new NextSingerWithdrawn());
                return;
            }

            if (card == shown) return;

            lock (_gate)
            {
                if (!_isAnnounced || _epoch != epoch) return;
                _shown = card;
                _epoch++;
            }

            Logger.LogInformation("Next singer card follows the queue: now {Singer}", card.Singer);
            await _broker.PublishAsync(new NextSingerAnnounced(card));
        }
        catch (Exception ex)
        {
            // The card already up stays as it was; the next queue change tries again.
            Logger.LogWarning(ex, "Could not update the next singer card after the queue moved");
        }
    }

    /// <summary>Marks the card down. Called holding the gate.</summary>
    private void MarkDown()
    {
        _isAnnounced = false;
        _announcedOver = null;
        _shown = null;
        _epoch++;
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
            _shown = card;
            _epoch++;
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

            MarkDown();
        }

        await _broker.PublishAsync(new NextSingerWithdrawn(), cancellationToken);
    }

    public void Dispose() => _subscriptions.Dispose();

    /// <summary>Completes once any rebuild the queue moving started has finished.</summary>
    internal Task FollowingAsync()
    {
        lock (_gate) return _following;
    }

    /// <summary>Marks the card down when the screen has already drawn over it, and says so.</summary>
    private void ClearIf(Func<PlaybackProgram?, bool> drawnOver)
    {
        lock (_gate)
        {
            if (!_isAnnounced || !drawnOver(_announcedOver)) return;

            MarkDown();
        }

        // Announced, not awaited: this runs inside another message's delivery.
        _broker.Announce(new NextSingerWithdrawn());
    }
}
