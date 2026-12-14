namespace KHost.Domain.Services.Playback;

/// <summary>The loaded song's volume, moved live from the song controls.</summary>
/// <remarks>Host-only, so not on the plugin-facing <c>IPlaybackService</c>: the same singleton,
/// registered again under this.</remarks>
public interface ISongVolumeControl
{
    /// <summary>The loaded file's level, percent of its own; 100 with nothing loaded.</summary>
    int SongVolume { get; }

    /// <summary>Moves the loaded file's level, remembers it for the file, and carries it to the room:
    /// a gain on a screen mixing the stems, else a rebuilt stream, as a key change is.</summary>
    Task SetSongVolumeAsync(int volume);
}

/// <summary>A display that can move the whole song's level itself, without a new encode.</summary>
/// <remarks>Host-only: only the host's own screen mixes, so no plugin display is asked.</remarks>
internal interface ISongVolumeDisplay
{
    /// <summary>False when the display would not take it, which costs a rebuild instead.</summary>
    Task<bool> SetSongVolumeAsync(int volume, CancellationToken cancellationToken = default);
}
