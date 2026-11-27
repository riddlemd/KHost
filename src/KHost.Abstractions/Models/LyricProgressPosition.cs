namespace KHost.Abstractions.Models;

/// <summary>Which edge the lyric progress sits against; Bottom is the zero value, so an old row
/// defaults there.</summary>
public enum LyricProgressPosition
{
    /// <summary>Along the bottom edge of the screen.</summary>
    Bottom = 0,

    /// <summary>Along the top edge of the screen.</summary>
    Top = 1,
}
