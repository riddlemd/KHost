using System.Text.Json;
using KHost.Common.Storage;
using KHost.Domain.Services;

namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>The newest version whose "What's new" this copy has shown, in <c>cache/whats-new.json</c>.</summary>
/// <remarks>A file of its own, not App Settings: it isn't a setting, and the settings overlay is the
/// host's to edit.</remarks>
public sealed class WhatsNewStore(string? cacheDirectory = null)
{
    public const string FileName = "whats-new.json";

    private readonly string _path = Path.Combine(cacheDirectory ?? AppPaths.Cache, FileName);

    private sealed record Record(string? LastSeenVersion);

    /// <summary>The version written down, or null when there is none or the file can't be read.</summary>
    public string? ReadLastSeen()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            return JsonSerializer.Deserialize<Record>(File.ReadAllText(_path))?.LastSeenVersion;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Writes the version down, saved whole (<see cref="WholeFiles"/>) so a crash never leaves half a file.</summary>
    public Task WriteLastSeenAsync(string version)
        => WholeFiles.SaveTextAsync(_path, JsonSerializer.Serialize(new Record(version)));
}
