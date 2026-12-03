namespace KHost.Abstractions.Models.Plugins;

/// <summary>A plugin theme that passed the host's checks: a <c>.css</c> file inside the plugin's folder,
/// under <see cref="MaxBytes"/>.</summary>
/// <param name="Id">The file's name less its extension; unique among the plugin's themes.</param>
/// <param name="Name">What the theme pickers show.</param>
/// <param name="Path">The stylesheet's absolute path.</param>
public sealed record PluginThemeFile(string Id, string Name, string Path)
{
    /// <summary>The largest stylesheet a plugin may ship as a theme: a theme sets variables, and a built-in
    /// one is a few kilobytes.</summary>
    public const int MaxBytes = 256 * 1024;
}
