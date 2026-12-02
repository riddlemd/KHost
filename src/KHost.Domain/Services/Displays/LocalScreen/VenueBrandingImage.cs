using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Media;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>The venue's branding picture as the screen loads it: the library row (for its own
/// scaling) and the address the screen reads it from. Shared by the idle card and the logo.</summary>
internal sealed record VenueBrandingImage(Media Media, string Url)
{
    /// <summary>Null for no venue, a venue with no branding image, or a branding row that is not a picture.</summary>
    public static async Task<VenueBrandingImage?> ReadAsync(Venue? venue, IServiceProvider? services)
    {
        if (venue?.Settings.BrandingImageMediaId is not { } brandingId
            || services?.GetService<IMediaService>() is not { } library
            || services.GetService<IMediaStreamService>() is not { } streams)
            return null;

        // A branding row pointing at a song would be handed over as an image URL serving nothing.
        return await library.ReadAsync(brandingId) is { } media && MediaFormats.IsImage(media.Format)
            ? new VenueBrandingImage(media, streams.BuildImageUrl(media.Id))
            : null;
    }
}
