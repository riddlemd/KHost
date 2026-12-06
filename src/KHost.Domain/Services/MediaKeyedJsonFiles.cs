using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>One JSON file per song, <c>&lt;folder&gt;/&lt;media id:N&gt;.json</c>, for work done on a
/// song once and kept (Beta: short mode, mixer help).</summary>
/// <remarks>Keyed by the media row, which outlives a single-use song's file being deleted and fetched
/// again. Written beside the file, flushed to disk and renamed over it, as
/// <see cref="JsonFileCacheService"/> saves, so a reader never sees half a file and a power cut leaves
/// the last whole copy. A file that can't be read or written is logged and treated as none: the
/// song's work is done again rather than trusted half-read.</remarks>
internal sealed class MediaKeyedJsonFiles<T>(string directory, JsonSerializerOptions json, ILogger logger) where T : class
{
    /// <summary>The song's file as it is on disk; null when there is none or it can't be read.</summary>
    public T? Read(Guid mediaId)
    {
        var path = PathOf(mediaId);
        if (!File.Exists(path)) return null;

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read {Path}; it is worked out again", path);
            return null;
        }
    }

    /// <summary>Every song with a file, by its media id.</summary>
    public IEnumerable<Guid> Songs()
    {
        if (!Directory.Exists(directory)) yield break;

        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var mediaId))
                yield return mediaId;
    }

    /// <summary>Writes the song's file whole; false (logged) when it could not be kept.</summary>
    public bool Write(Guid mediaId, T value)
    {
        var path = PathOf(mediaId);
        var temporary = path + ".tmp";

        try
        {
            Directory.CreateDirectory(directory);

            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not keep {Path}", path);

            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { /* left for the next write */ }

            return false;
        }
    }

    private string PathOf(Guid mediaId) => Path.Combine(directory, $"{mediaId:N}.json");
}
