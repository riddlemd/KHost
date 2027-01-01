using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>One JSON file per song, <c>&lt;folder&gt;/&lt;media id:N&gt;.json</c>, for work done on a
/// song once and kept (Beta: short mode, mixer help).</summary>
/// <remarks>Keyed by the media row, which outlives a single-use song's file being deleted and fetched
/// again. Saved whole (<see cref="WholeFiles"/>), so a reader never sees half a file and a power cut
/// leaves the last whole copy. A file that can't be read or written is logged and treated as none: the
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
    /// <remarks>Asynchronous because a host's short-mode switch flips write from the console: a brief
    /// hold on Windows is waited out without holding up the console's thread.</remarks>
    public async Task<bool> WriteAsync(Guid mediaId, T value)
    {
        var path = PathOf(mediaId);

        try
        {
            await WholeFiles.SaveAsync(path, (stream, token) => JsonSerializer.SerializeAsync(stream, value, json, token));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not keep {Path}", path);
            return false;
        }
    }

    private string PathOf(Guid mediaId) => Path.Combine(directory, $"{mediaId:N}.json");
}
