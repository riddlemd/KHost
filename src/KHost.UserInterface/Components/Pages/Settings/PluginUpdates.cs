using System.Globalization;
using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;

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
            parts.Add(PluginMeta.FormatSize(size));

        return string.Join(" · ", parts);
    }
}

/// <summary>Works out an installed plugin's update from the catalog, the staging folder and the
/// installs running now: the same rules the Available tab's Update button follows.</summary>
internal static class PluginUpdates
{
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

        if (release is null || !PluginVersion.IsNewer(release.Version, manifest.Version)) return null;

        var downloading = installs.Any(i =>
            i.PluginId == manifest.Id && i.State is PluginInstallState.Downloading or PluginInstallState.Verifying);

        return new(plugin.DisplayName, entry, release, downloading ? PluginUpdateState.Downloading : PluginUpdateState.Available);
    }
}
