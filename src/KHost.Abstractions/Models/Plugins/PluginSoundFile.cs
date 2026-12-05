namespace KHost.Abstractions.Models.Plugins;

/// <summary>A Sound Board clip a plugin ships that passed the host's checks: an audio file inside the
/// plugin's folder, of a type the console can play, under <see cref="MaxBytes"/>.</summary>
/// <param name="Id">The file's name less its extension; unique among the plugin's sounds.</param>
/// <param name="Name">What the pad editor shows.</param>
/// <param name="Path">The audio file's absolute path.</param>
public sealed record PluginSoundFile(string Id, string Name, string Path)
{
    /// <summary>The largest clip a plugin may ship: a pad plays a few seconds, and a built-in is well
    /// under a megabyte.</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>The audio types a pad can play, by extension, with the type each is served as.</summary>
    public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = "audio/mpeg",
        [".m4a"] = "audio/mp4",
        [".aac"] = "audio/aac",
        [".ogg"] = "audio/ogg",
        [".opus"] = "audio/ogg",
        [".wav"] = "audio/wav",
        [".flac"] = "audio/flac",
    };
}
