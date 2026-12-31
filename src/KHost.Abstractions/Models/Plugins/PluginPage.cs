namespace KHost.Abstractions.Models.Plugins;

/// <summary>A page a plugin ships that passed the host's checks: a folder inside the plugin's own, holding an
/// entry <c>.html</c> file, only files of the <see cref="ContentTypes"/>, no symbolic link, under
/// <see cref="MaxTotalBytes"/> in all.</summary>
/// <param name="Key">The page's key; unique among the plugin's pages.</param>
/// <param name="Title">What the dialog and the Plugins-page button show.</param>
/// <param name="Folder">The page folder's absolute path.</param>
/// <param name="Entry">The entry file, relative to <paramref name="Folder"/>, with forward slashes.</param>
/// <param name="Icon">The Plugins-page button's Bootstrap Icons name, or null.</param>
/// <remarks>Added in contracts 1.8.0.</remarks>
public sealed record PluginPage(string Key, string Title, string Folder, string Entry, string? Icon)
{
    /// <summary>The most a plugin's page folder may hold, every served file counted: a page is a small app, and
    /// its data comes from the plugin through <see cref="Services.IPluginPageHandler"/>.</summary>
    public const long MaxTotalBytes = 5 * 1024 * 1024;

    /// <summary>The entry file of a page whose manifest names none.</summary>
    public const string DefaultEntry = "index.html";

    /// <summary>The files a page may ship, by extension, with the type each is served as. Anything else in the
    /// folder is never served.</summary>
    public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".woff2"] = "font/woff2",
    };
}
