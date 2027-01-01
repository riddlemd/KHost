namespace KHost.Abstractions.Models;

/// <summary>What a CD+G song's words play over. KeepDisc is the zero value, so a venue saved before the
/// setting existed reads as it always looked, with no backfill.</summary>
/// <remarks>Added in contracts 1.8.0.</remarks>
public enum CdgBackground
{
    /// <summary>The disc's own picture, background and all, as every display has always shown it.</summary>
    KeepDisc = 0,

    /// <summary>The disc's background is see-through, so its words and outlines go over what a
    /// timed-lyric song gets under its words: the performance's own background, else the venue's
    /// visualization playlist. A display that cannot draw the disc itself keeps the disc's.</summary>
    ShowVenue = 1,
}
