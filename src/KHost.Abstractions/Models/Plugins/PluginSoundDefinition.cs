namespace KHost.Abstractions.Models.Plugins;

/// <summary>One Sound Board clip a plugin ships, as its manifest declares it.</summary>
/// <remarks>Added in contracts 1.4.0: an older host refuses a plugin that ships only sounds.</remarks>
public sealed class PluginSoundDefinition
{
    /// <summary>The name the pad editor shows. Blank: the file's name, in title case.</summary>
    public string? Name { get; set; }

    /// <summary>The audio file, relative to the manifest's folder. Its name, less the extension, is the
    /// sound's id: lowercase letters, digits and dashes.</summary>
    public required string File { get; set; }
}
