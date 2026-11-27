namespace KHost.Abstractions.Models;

/// <summary>How big the lyric progress is drawn, in steps rather than pixels, since only the display
/// knows its own resolution.</summary>
/// <remarks>A venue's saved settings hold this by number, so the values keep their order; a new
/// step is appended, never inserted.</remarks>
public enum LyricProgressSize
{
    /// <summary>The smallest step.</summary>
    Small = 0,

    /// <summary>The default when nothing is chosen.</summary>
    Medium = 1,

    /// <summary>For a big room, or a screen the singer stands far from.</summary>
    Large = 2,
}
