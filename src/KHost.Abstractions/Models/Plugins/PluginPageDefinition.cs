namespace KHost.Abstractions.Models.Plugins;

/// <summary>One page a plugin ships, as its manifest declares it: a folder of HTML, styles and scripts the host
/// serves and opens in a dialog, beside the plugin's row on the Plugins page.</summary>
/// <remarks>Added in contracts 1.8.0; an older host ignores it. The page talks to the plugin through
/// <see cref="Services.IPluginPageHandler"/>, styles itself with the host's page kit
/// (<c>/plugins/_kit/page-kit.css</c> and <c>/plugins/_kit/page-kit.js</c>), and is also reachable in a
/// browser tab at the same address.</remarks>
public sealed class PluginPageDefinition
{
    /// <summary>Names the page in its address (<c>/plugins/{id}/pages/{key}/</c>) and in
    /// <see cref="Interactions.Requests.ShowPluginPageRequest"/>: lowercase letters, digits and dashes, unique
    /// within the manifest.</summary>
    public required string Key { get; set; }

    /// <summary>The dialog's title and the Plugins-page button's label. Blank: the key, in title case.</summary>
    public string? Title { get; set; }

    /// <summary>The folder holding the page's files, relative to the manifest's folder. A subfolder: the
    /// plugin's own folder (its assemblies, its manifest) is never served.</summary>
    /// <remarks>Only <c>.html</c>, <c>.css</c>, <c>.js</c>, <c>.svg</c>, <c>.png</c> and <c>.woff2</c> files
    /// are served, 5 MB in all; nothing outside the folder and no symbolic link.</remarks>
    public required string Folder { get; set; }

    /// <summary>The <c>.html</c> file the page opens on, relative to <see cref="Folder"/>. Blank:
    /// <c>index.html</c>.</summary>
    public string? Entry { get; set; }

    /// <summary>Bootstrap Icons name drawn before the Plugins-page button's label, without the <c>bi-</c>
    /// prefix, or null for a label on its own.</summary>
    public string? Icon { get; set; }
}
