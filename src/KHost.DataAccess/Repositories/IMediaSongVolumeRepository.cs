namespace KHost.DataAccess.Repositories;

/// <summary>Each library file's remembered song volume.</summary>
/// <remarks>Host-only: no plugin reaches it. The Domain's playback owns the range and the default;
/// this stores and returns the number.</remarks>
public interface IMediaSongVolumeRepository
{
    /// <summary>The file's volume as stored, or null when it plays at its own level.</summary>
    Task<int?> ReadAsync(Guid mediaId);

    /// <summary>Stores <paramref name="volume"/> for the file; null removes the row, so the file plays
    /// at its own level again.</summary>
    Task SaveAsync(Guid mediaId, int? volume);
}
