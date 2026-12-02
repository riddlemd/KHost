using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.QrCodes;

/// <summary>Holds what every owner is offering and answers with the one the venue picked.</summary>
/// <remarks>Registering and showing stay separate, so a switch mid-show is instant. A display asks
/// for the offer on each change it hears and owns how it is drawn; this only says when it moved.</remarks>
public sealed class QrCodeService : BaseService, IQrCodeService
{
    private readonly IMessageBroker _broker;
    private readonly IVenuesService _venuesService;

    // Resolved on use, never in the constructor: taking IPlaybackService there closes a DI ring when a
    // plugin both shows a QR code and gates playback (this service -> playback -> the plugin's own gate).
    private readonly IServiceProvider _services;
    private IPlaybackService? _playbackService;

    private IPlaybackService Playback => _playbackService ??= _services.GetRequiredService<IPlaybackService>();

    // Singleton, so the codes are guarded rather than assumed single-threaded: a plugin shows one
    // off its own task while a venue edit is recomposing.
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>What each owner is currently offering. At most one of them is ever offered.</summary>
    private readonly Dictionary<string, (long Claim, QrCodeRegistration Code)> _codes = [];

    private long _claims;

    public QrCodeService(
        ILogger<QrCodeService> logger,
        IVenuesService venuesService,
        IServiceProvider services,
        IMessageBroker broker)
        : base(logger)
    {
        _broker = broker;
        _venuesService = venuesService;
        _services = services;
    }

    public async Task RegisterAsync(QrCodeRegistration code)
    {
        await _lock.WaitAsync();
        try
        {
            _codes[code.OwnerId] = (++_claims, code);
        }
        finally
        {
            _lock.Release();
        }

        Logger.LogInformation("{OwnerId} registered a QR code", code.OwnerId);

        // Awaited, so a caller registering during a show knows every display has been told.
        await _broker.PublishAsync(new QrCodeOfferChanged());
    }

    public async Task UnregisterAsync(string ownerId)
    {
        bool removed;

        await _lock.WaitAsync();
        try
        {
            removed = _codes.Remove(ownerId);
        }
        finally
        {
            _lock.Release();
        }

        // A caller withdrawing what it never registered is not worth a redraw, nor a
        // complaint: unregistering on the way out is the right shape either way.
        if (!removed)
            return;

        Logger.LogInformation("{OwnerId} withdrew its QR code", ownerId);

        await _broker.PublishAsync(new QrCodeOfferChanged());
    }

    public async Task<QrCodeRegistration?> ReadRegisteredAsync(string ownerId)
    {
        await _lock.WaitAsync();
        try
        {
            return _codes.TryGetValue(ownerId, out var entry) ? entry.Code : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<QrCodeOffer?> ReadOfferAsync(CancellationToken cancellationToken = default)
    {
        var settings = (await _venuesService.ReadSelectedVenueAsync())?.Settings;

        // Nothing named is nothing shown, and that's the default: a code goes up because someone chose it,
        // not because a plugin happened to register one.
        if (settings?.QrCodeSource is not { Length: > 0 } source)
            return null;

        // Placed nowhere is shown nowhere; shown at no moment of a song is down while someone sings.
        // The local screen applies the finer moments itself; a display that only knows corners gets
        // the code whenever the layout shows it at all.
        var layout = ScreenLayouts.Resolve(settings);
        var placed = layout.Find(ScreenItem.GuestQrCode);
        if (placed.Slot == ScreenSlot.Off)
            return null;

        if ((placed.Moments & ScreenMoments.Singing) == 0 && Playback.CurrentPerformance is not null)
            return null;

        QrCodeRegistration? chosen;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            // Every other owner's code is held, not shown. They keep registering against a venue
            // that may pick them later, and nothing has to be told it was passed over.
            chosen = _codes.TryGetValue(source, out var entry) ? entry.Code : null;
        }
        finally
        {
            _lock.Release();
        }

        // The chosen source has nothing to offer yet: a plugin that is not signed in, or one that
        // withdrew. The venue's choice stands; there is simply nothing to show against it.
        if (chosen is null)
            return null;

        // A code that says what it is for comes down once the venue offers none of it; one that
        // says nothing is shown as it always was.
        if (chosen.Features != QrCodeFeatures.None && (chosen.Features & OpenFeatures(settings)) == QrCodeFeatures.None)
            return null;

        return new QrCodeOffer
        {
            Payload = chosen.Payload,
            Caption = chosen.Caption,

            // The venue's, with no way for a plugin to say otherwise: it is the venue's room.
            Corner = settings.QrCodeCorner,
            Size = settings.QrCodeSize,

            // A venue never asked stores zero, which means "no preference" rather than "none".
            SafeZone = settings.QrCodeSafeZone > 0 ? settings.QrCodeSafeZone : null,
            // Its corner's margin: each edge has its own now, and a corner display clears both.
            Offset = layout.CornerMargin(ScreenItem.GuestQrCode) is > 0 and var offset ? offset : null,
        };
    }

    /// <summary>What the venue lets a guest do from their phone right now.</summary>
    private static QrCodeFeatures OpenFeatures(Venue.VenueSettings settings)
    {
        // No venue setting closes editing a guest's own songs yet, so it is open whatever the rest say.
        var open = QrCodeFeatures.QueueEdit;

        if (settings.AllowGuestRemote)
            open |= QrCodeFeatures.SongEnqueue;

        if (settings.ShowQueueToGuests)
            open |= QrCodeFeatures.QueueView;

        if (settings.TippingEnabled)
            open |= QrCodeFeatures.Tipping;

        return open;
    }
}
