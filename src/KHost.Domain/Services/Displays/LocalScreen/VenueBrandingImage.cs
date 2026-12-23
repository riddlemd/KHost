using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Media;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>One of the venue's pictures as the screen loads it: the library row (for its own
/// scaling) and the address the screen reads it from. Shared by the idle card (the placeholder
/// image), the venue logo and the host logo.</summary>
internal sealed record VenueBrandingImage(Media Media, string Url)
{
    /// <summary>Null for no id, or a row that is missing or not a picture.</summary>
    /// <param name="mediaId">The venue setting naming the picture (e.g.
    /// <see cref="Venue.VenueSettings.BrandingImageMediaId"/>).</param>
    /// <param name="services">Where the library and the stream service are found.</param>
    public static async Task<VenueBrandingImage?> ReadAsync(Guid? mediaId, IServiceProvider? services)
    {
        if (mediaId is not { } id
            || services?.GetService<IMediaService>() is not { } library
            || services.GetService<IMediaStreamService>() is not { } streams)
            return null;

        // A row pointing at a song would be handed over as an image URL serving nothing.
        return await library.ReadAsync(id) is { } media && MediaFormats.IsImage(media.Format)
            ? new VenueBrandingImage(media, streams.BuildImageUrl(media.Id))
            : null;
    }
}
