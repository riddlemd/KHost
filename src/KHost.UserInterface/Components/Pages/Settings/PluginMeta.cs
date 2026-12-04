using System.Globalization;
using KHost.Abstractions.Models.Plugins;

namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>One item on a plugin row's meta line: an icon and a few words, with the full words in its
/// hover text. <see cref="Url"/> makes it a link that opens in the system browser.</summary>
public sealed record PluginMetaItem(string Icon, string Text, string Title, string? Url = null);

/// <summary>Builds the meta line under a plugin row's description from what the manifest or the
/// catalog declares. Anything the publisher left out is simply not listed.</summary>
internal static class PluginMeta
{
    /// <summary>Author, licence, website, source and help for an installed plugin.</summary>
    public static IReadOnlyList<PluginMetaItem> ForInstalled(PluginManifest? manifest)
    {
        if (manifest is null) return [];

        var items = new List<PluginMetaItem>();

        AddAuthorAndLicense(items, manifest.Author, manifest.License);
        AddLink(items, "globe2", manifest.Homepage, url => HostOf(url), "Website: opens in your browser");
        AddLink(items, "code-slash", manifest.Repository, _ => "Source", "Source code: opens in your browser");
        AddLink(items, "life-preserver", manifest.Support, _ => "Help", "Help and problem reports: opens in your browser");

        return items;
    }

    /// <summary>Author, licence, release date, download size and website for a catalog entry. The
    /// source link already has its own button on the row.</summary>
    public static IReadOnlyList<PluginMetaItem> ForAvailable(PluginCatalogEntry entry, PluginCatalogRelease? release)
    {
        var items = new List<PluginMetaItem>();

        AddAuthorAndLicense(items, entry.Author, entry.License);

        if (release?.Released is { } released)
        {
            items.Add(new("calendar3", $"Released {released.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}",
                "When this version was published"));
        }

        if (release?.SizeBytes is { } size and > 0)
            items.Add(new("download", FormatSize(size), "Download size"));

        AddLink(items, "globe2", entry.Homepage, url => HostOf(url), "Website: opens in your browser");

        return items;
    }

    /// <summary>An absolute http(s) URL, or null: anything else is shown as nothing rather than as a
    /// link that would hand the OS a file path or a custom scheme.</summary>
    internal static string? SafeUrl(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
           && uri.Scheme is "https" or "http"
            ? uri.ToString()
            : null;

    /// <summary>The site's name without "www.", which is what a host recognises at a glance.</summary>
    internal static string HostOf(string url)
    {
        var host = new Uri(url).Host;

        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    internal static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString(unit == 0 ? "0" : "0.#", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    private static void AddAuthorAndLicense(List<PluginMetaItem> items, string? author, string? license)
    {
        if (!string.IsNullOrWhiteSpace(author))
            items.Add(new("person", $"by {author.Trim()}", "Author"));

        if (!string.IsNullOrWhiteSpace(license))
            items.Add(new("file-earmark-text", license.Trim(), "Licence"));
    }

    private static void AddLink(List<PluginMetaItem> items, string icon, string? value, Func<string, string> text, string title)
    {
        if (SafeUrl(value) is { } url)
            items.Add(new(icon, text(url), $"{title} ({url})", url));
    }
}
