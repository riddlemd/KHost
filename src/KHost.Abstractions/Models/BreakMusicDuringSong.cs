namespace KHost.Abstractions.Models;

/// <summary>What a singer's song (or an ad with its own audio) does to break music, and what comes
/// back when the room is free again. One choice, because the ways back exclude each other. A venue
/// setting (<see cref="Venue.VenueSettings.BreakMusicDuringSong"/>).</summary>
public enum BreakMusicDuringSong
{
    /// <summary>Stopped for the song, then started again on the track it left. Providers driving
    /// another app pick up where they were; the host's own playlists move on.</summary>
    SameTrack = 0,

    /// <summary>Stopped for the song, then back on the next track, from its beginning.</summary>
    NewTrack = 1,

    /// <summary>Faded to silence and kept playing through the song, then faded back up from wherever
    /// the track has got to. A provider that can't go silent is stopped instead.</summary>
    KeepPlayingSilent = 2,
}
