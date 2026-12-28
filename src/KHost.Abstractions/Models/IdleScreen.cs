namespace KHost.Abstractions.Models;

/// <summary>What the screen shows while nothing plays. PlaceholderImage is the zero value, so a venue
/// saved before the setting existed reads as it always looked, with no backfill.</summary>
public enum IdleScreen
{
    /// <summary>The venue's placeholder image (<see cref="Venue.VenueSettings.BrandingImageMediaId"/>), or
    /// the display's own placeholder when the venue has none.</summary>
    PlaceholderImage = 0,

    /// <summary>An entry from <see cref="Venue.VenueSettings.IdleVisualisationPlaylistId"/>, one per idle
    /// stretch. No playlist, or nothing in it a display can draw, shows the placeholder image.</summary>
    Visualization = 1,

    /// <summary>An empty screen in the venue's background color: no picture, no placeholder text.</summary>
    Blank = 2,
}
