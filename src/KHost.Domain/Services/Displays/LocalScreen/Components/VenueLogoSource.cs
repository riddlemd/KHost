using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The venue's branding image, small; nothing for a venue with none, or one whose branding
/// row is not a picture.</summary>
internal sealed class VenueLogoSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.VenueLogo;

    /// <summary>Nothing of its own: the picture is the venue's, and a venue edit redraws every component.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed) => new SubscriptionSet();

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
        => await VenueBrandingImage.ReadAsync(context.Venue, context.Services) is { } branding
            ? new VenueLogoContent { ImageUrl = branding.Url }
            : null;
}
