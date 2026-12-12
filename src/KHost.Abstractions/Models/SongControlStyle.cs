namespace KHost.Abstractions.Models;

/// <summary>Which shape the console's key, tempo and vocal controls take. Presentation only: both
/// drive the same values. Sliders is the zero value, so a venue saved before the setting existed
/// reads as Sliders with no backfill.</summary>
public enum SongControlStyle
{
    /// <summary>A straight fader per control.</summary>
    Sliders = 0,

    /// <summary>A round dial per control.</summary>
    Dials = 1,
}
