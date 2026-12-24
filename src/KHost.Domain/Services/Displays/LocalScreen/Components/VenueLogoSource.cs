using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The venue's logo (<see cref="Venue.VenueSettings.VenueLogoMediaId"/>), small; nothing for
/// a venue with none, or one whose logo row is not a picture. Not the placeholder image, which is
/// the idle card's.</summary>
internal sealed class VenueLogoSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.VenueLogo;

    /// <summary>Nothing of its own: the picture is the venue's, and a venue edit redraws every component.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed) => new SubscriptionSet();

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
        => await VenueBrandingImage.ReadAsync(context.Venue?.Settings.VenueLogoMediaId, context.Services) is { } logo
            ? new VenueLogoContent { ImageUrl = logo.Url }
            : null;
}
