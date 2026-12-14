namespace KHost.DataAccess.Models;

/// <summary>How loud one file plays, remembered for the file: one row per library file the host has
/// turned up or down, beside the media row, so the media model a plugin sees gains no column.</summary>
internal class MediaSongVolume
{
    /// <summary>The library row's id; deleting the row deletes this.</summary>
    public Guid MediaId { get; set; }

    /// <summary>Percent of the file's own level. A file at 100 has no row.</summary>
    public int Volume { get; set; }
}
