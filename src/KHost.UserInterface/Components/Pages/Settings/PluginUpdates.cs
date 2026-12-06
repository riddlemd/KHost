using System.Globalization;
using System.Net;
using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>Where a newer catalog release of an installed plugin stands, for its Installed row.</summary>
public enum PluginUpdateState
{
    /// <summary>The catalog has a newer release this host can run; nothing is under way.</summary>
    Available,
    /// <summary>That release is downloading or being checked.</summary>
    Downloading,
    /// <summary>A release is staged and installs on the next start.</summary>
    Staged,
    /// <summary>Staging failed; <see cref="PluginUpdate.Error"/> says why.</summary>
    Failed,
}

/// <summary>An installed plugin's update, as its Installed row and the updates line show it.</summary>
public sealed record PluginUpdate(
    string PluginName, PluginCatalogEntry Entry, PluginCatalogRelease? Release, PluginUpdateState State, string? Error = null)
{
    /// <summary>The release's version, date and size: what the Update button's tooltip says.</summary>
    public string Describe()
    {
        if (Release is null) return Entry.Name;

        var parts = new List<string> { $"v{Release.Version}" };

        if (Release.Released is { } released)
            parts.Add($"released {released.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}");
        if (Release.SizeBytes is { } size and > 0)
            parts.Add(ByteSizeText.Format(size));

        return string.Join(" · ", parts);
    }
}

/// <summary>Works out an installed plugin's update from the catalog, the staging folder and the
/// installs running now. Both tabs ask <see cref="NewerRelease"/> whether there is an update and show
/// <see cref="ConfirmationMessage"/> before one starts, so the two never disagree.</summary>
internal static class PluginUpdates
{
    /// <summary>The catalog's newest release this host can run, when it is newer than
    /// <paramref name="installedVersion"/>; null when there is none, or it needs another KHost.</summary>
    public static PluginCatalogRelease? NewerRelease(PluginCatalogEntry entry, string installedVersion)
        => entry.LatestCompatibleRelease() is { } release && PluginVersion.IsNewer(release.Version, installedVersion)
            ? release
            : null;

    /// <summary>The confirmation shown before plugins are installed or updated: who publishes each, and
    /// what a plugin can reach. The words are markup; every name is encoded here.</summary>
    public static string ConfirmationMessage(IReadOnlyList<(string Name, string Version, string? Author)> plugins, bool update)
    {
        static string Line((string Name, string Version, string? Author) p)
            => $"{WebUtility.HtmlEncode(p.Name)} {WebUtility.HtmlEncode(p.Version)}"
             + $" is published by {WebUtility.HtmlEncode(p.Author ?? "an unnamed publisher")}.";

        var list = plugins.Count == 1
            ? $"<p>{Line(plugins[0])}</p>"
            : $"<ul>{string.Concat(plugins.Select(p => $"<li>{Line(p)}</li>"))}</ul>";

        return list
            + "<p>A plugin runs inside KHost with the same access to this machine as KHost itself. "
            + (update
                ? "Update only from publishers you trust. Updates install the next time KHost starts.</p>"
                : "Install it only if you trust its publisher.</p>");
    }

    public static PluginUpdate? For(
        DiscoveredPlugin plugin, IReadOnlyList<PluginCatalogEntry> catalog, PluginStagingState staging,
        IReadOnlyList<PluginInstallInfo> installs, bool pendingRemoval)
    {
        // A folder going away on the next start has nothing to update.
        if (pendingRemoval || plugin.Manifest is not { } manifest) return null;
        if (catalog.FirstOrDefault(e => e.Id == manifest.Id) is not { } entry) return null;

        // Only a release this host can run counts; a newer one that needs another KHost does not.
        var release = entry.LatestCompatibleRelease();

        if (staging.Failures.TryGetValue(manifest.Id, out var error))
            return new(plugin.DisplayName, entry, release, PluginUpdateState.Failed, error);
        if (staging.Installs.Contains(manifest.Id))
            return new(plugin.DisplayName, entry, release, PluginUpdateState.Staged);

        if (NewerRelease(entry, manifest.Version) is null) return null;

        var downloading = installs.Any(i =>
            i.PluginId == manifest.Id && i.State is PluginInstallState.Downloading or PluginInstallState.Verifying);

        return new(plugin.DisplayName, entry, release, downloading ? PluginUpdateState.Downloading : PluginUpdateState.Available);
    }
}
