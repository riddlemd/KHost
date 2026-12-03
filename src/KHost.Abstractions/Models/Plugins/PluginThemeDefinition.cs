namespace KHost.Abstractions.Models.Plugins;

/// <summary>One console theme a plugin ships, as its manifest declares it.</summary>
/// <remarks>The stylesheet sets the console's <c>--kh-*</c> variables on <c>:root</c>, as a built-in theme's
/// does; the Themes page's Duplicate reads those values into an editable copy.</remarks>
public sealed class PluginThemeDefinition
{
    /// <summary>The name the theme pickers show. Blank: the file's name, in title case.</summary>
    public string? Name { get; set; }

    /// <summary>The <c>.css</c> file, relative to the manifest's folder. Its name, less the extension, is
    /// the theme's id: lowercase letters, digits and dashes.</summary>
    public required string File { get; set; }
}
