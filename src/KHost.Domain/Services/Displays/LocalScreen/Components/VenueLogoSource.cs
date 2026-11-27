using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Media;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The venue's branding image, small; nothing for a venue with none, or one whose branding
/// row is not a picture.</summary>
internal sealed class VenueLogoSource : IScreenComponentSource
{
    public ScreenItem Item => ScreenItem.VenueLogo;

    /// <summary>Nothing of its own: the picture is the venue's, and a venue edit redraws every component.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed) => new SubscriptionSet();

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (context.Venue?.Settings.BrandingImageMediaId is not { } brandingId
            || context.Services?.GetService<IMediaService>() is not { } library
            || context.Services.GetService<IMediaStreamService>() is not { } streams)
            return null;

        // A branding row pointing at a song would be handed over as an image URL serving nothing.
        return await library.ReadAsync(brandingId) is { } media && MediaFormats.IsImage(media.Format)
            ? new VenueLogoContent { ImageUrl = streams.BuildImageUrl(media.Id) }
            : null;
    }
}
