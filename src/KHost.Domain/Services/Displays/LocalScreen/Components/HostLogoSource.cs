using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The host's (the KJ company's) logo (<see cref="Venue.VenueSettings.HostLogoMediaId"/>),
/// small; nothing when none is set, or the row is not a picture.</summary>
/// <remarks>A venue setting like the rest: the venue read with the host picked tonight carries the
/// host's own value, so nothing here knows about hosts.</remarks>
internal sealed class HostLogoSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.HostLogo;

    /// <summary>Nothing of its own: the picture is a venue setting, and a venue edit (or a host
    /// change, which reads as one) redraws every component.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed) => new SubscriptionSet();

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
        => await VenueBrandingImage.ReadAsync(context.Venue?.Settings.HostLogoMediaId, context.Services) is { } logo
            ? new HostLogoContent { ImageUrl = logo.Url }
            : null;
}
