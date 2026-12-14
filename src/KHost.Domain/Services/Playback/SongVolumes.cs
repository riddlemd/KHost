using KHost.DataAccess.Repositories;

namespace KHost.Domain.Services.Playback;

/// <summary>Each library file's remembered song volume, and the level of the file loaded now.</summary>
/// <remarks>Host-only, so the plugin-facing models and the render request gain nothing: the host's
/// own encodes ask <see cref="For"/> by the path they open, and the screen's load asks
/// <see cref="Loaded"/>. A file at <see cref="SongVolumeLevels.Default"/> keeps no row.</remarks>
public interface ISongVolumes
{
    /// <summary>The file's remembered volume; <see cref="SongVolumeLevels.Default"/> for one never moved.</summary>
    Task<int> ReadAsync(Guid mediaId);

    /// <summary>Remembers <paramref name="volume"/> for the file, held to the range.</summary>
    Task SaveAsync(Guid mediaId, int volume);

    /// <summary>The level of the file playback has loaded: <see cref="SongVolumeLevels.Default"/> with none.</summary>
    int Loaded { get; }

    /// <summary>The level an encode of <paramref name="filePath"/> plays at: the loaded file's, else
    /// <see cref="SongVolumeLevels.Default"/>, so an encode of anything else is never touched.</summary>
    int For(string filePath);

    /// <summary>Playback loaded <paramref name="filePath"/> at <paramref name="volume"/>; null for
    /// nothing loaded, or something with no level of its own (an ad).</summary>
    void Load(string? filePath, int volume);
}

internal sealed class SongVolumes(IMediaSongVolumeRepository repository) : ISongVolumes
{
    // Swapped whole, never edited: read by encodes on other threads, so a path never meets
    // another file's level.
    private LoadedLevel _loaded = new(null, SongVolumeLevels.Default);

    public async Task<int> ReadAsync(Guid mediaId)
        => SongVolumeLevels.Clamp(await repository.ReadAsync(mediaId) ?? SongVolumeLevels.Default);

    public Task SaveAsync(Guid mediaId, int volume)
    {
        var level = SongVolumeLevels.Clamp(volume);
        return repository.SaveAsync(mediaId, level == SongVolumeLevels.Default ? null : level);
    }

    public int Loaded => Volatile.Read(ref _loaded).Volume;

    public int For(string filePath)
    {
        var loaded = Volatile.Read(ref _loaded);
        return loaded.Path is not null && string.Equals(loaded.Path, filePath, StringComparison.Ordinal)
            ? loaded.Volume
            : SongVolumeLevels.Default;
    }

    public void Load(string? filePath, int volume)
        => Volatile.Write(ref _loaded, filePath is null
            ? new LoadedLevel(null, SongVolumeLevels.Default)
            : new LoadedLevel(filePath, SongVolumeLevels.Clamp(volume)));

    private sealed record LoadedLevel(string? Path, int Volume);
}
