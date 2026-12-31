using KHost.Abstractions.Models;
using KHost.Common.Media;

namespace KHost.Domain.Services.Playback;

/// <summary>The one rule for whether an ad runs its own length, for playback's clock and for the
/// Edit Playlist box that takes the line's Duration.</summary>
/// <remarks>Host-only: not a plugin contract.</remarks>
public static class AdRunLength
{
    /// <summary>The length <paramref name="visual"/> runs by itself: a video of known length runs its
    /// own, whatever a line says. Null for a still, no visual, or a video whose length is unknown
    /// (none stored, or zero), which run for the line's Duration.</summary>
    public static TimeSpan? OwnLengthOf(Media? visual)
        => visual is { Duration: { } length } && length > TimeSpan.Zero && !MediaFormats.IsImage(visual.Format) ? length : null;
}
