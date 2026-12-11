using KHost.Abstractions.Models;
using KHost.Common.Media;

namespace KHost.Domain.Services.Playback;

/// <summary>Where the backing voices start on a song nobody has mixed: the selected venue's
/// "Default backing vocals volume" (<see cref="Venue.VenueSettings.DefaultBackingVolume"/>).</summary>
public static class DefaultBacking
{
    /// <summary>The level <paramref name="settings"/> give: their own, else full; held to a fader's
    /// range, since a hand-edited level reaches ffmpeg as a volume multiplier.</summary>
    public static int Of(Venue.VenueSettings? settings)
        => AudioLevels.ClampVolume(settings?.DefaultBackingVolume ?? AudioMix.DefaultBackingVolume);
}
