using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;

namespace KHost.CatalogSync;

/// <summary>What one synced release says about a plugin, gathered from the payload and the repo.</summary>
public sealed record SyncFacts
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public string? Author { get; init; }

    public string? Description { get; init; }

    public required string Repository { get; init; }

    public string? Homepage { get; init; }

    public string? License { get; init; }

    public IReadOnlyList<string> Capabilities { get; init; } = [];

    public required PluginCatalogRelease Release { get; init; }
}

public static class CatalogMerge
{
    /// <summary>The release row for a build needing <paramref name="required"/>, carrying both the
    /// contracts version and the legacy plugin API number hosts predating it read.</summary>
    public static PluginCatalogRelease ReleaseFor(string version, ContractsVersion required) => new()
    {
        Version = version,
        ContractsVersion = required.ToString(),
        ApiVersion = LegacyApiVersionFor(required),
    };

    /// <summary>The plugin API number a host predating contracts versions reads: 8 for a build that
    /// runs on contracts 0.61, else one past it, which such a host refuses as needing a newer KHost.</summary>
    public static int LegacyApiVersionFor(ContractsVersion required)
        => required.Major == ContractsVersion.Legacy.Major && required.Minor == ContractsVersion.Legacy.Minor
            ? PluginRequirements.LegacyApiVersion
            : PluginRequirements.LegacyApiVersion + 1;

    /// <summary>Folds one release into the catalog in place.</summary>
    /// <remarks>Re-running with the same release is a no-op, so pointing at a tag twice is safe.</remarks>
    public static void Apply(PluginCatalog catalog, SyncFacts facts)
    {
        var entry = catalog.Plugins.Find(p => p.Id == facts.Id);

        if (entry is null)
        {
            entry = new PluginCatalogEntry { Id = facts.Id };
            catalog.Plugins.Add(entry);
        }

        // Only blanks are filled from the payload. A description someone wrote for the browse list
        // is usually better than the manifest's, and a sync must not undo that edit.
        if (string.IsNullOrWhiteSpace(entry.Name)) entry.Name = facts.Name;
        if (string.IsNullOrWhiteSpace(entry.Author)) entry.Author = facts.Author;
        if (string.IsNullOrWhiteSpace(entry.Description)) entry.Description = facts.Description;
        if (string.IsNullOrWhiteSpace(entry.Repository)) entry.Repository = facts.Repository;
        if (string.IsNullOrWhiteSpace(entry.Homepage)) entry.Homepage = facts.Homepage;
        if (string.IsNullOrWhiteSpace(entry.License)) entry.License = facts.License;
        if (entry.Capabilities.Count == 0 && facts.Capabilities.Count > 0)
            entry.Capabilities = [.. facts.Capabilities];

        // Keyed by version *and* platform: one version can ship a neutral build alongside a
        // per-platform one, and matching on version alone would have the second evict the first.
        entry.Releases.RemoveAll(r => string.Equals(r.Version, facts.Release.Version, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(r.Rid ?? string.Empty, facts.Release.Rid ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        entry.Releases.Add(facts.Release);

        entry.Releases.Sort((a, b) =>
        {
            var byVersion = PluginVersion.Compare(b.Version, a.Version);

            if (byVersion != 0)
                return byVersion;

            // Ordinal tiebreaks so releases that parse equal (1.0 and 1.0.0, or one version's two
            // platform builds) still order the same way on every run, keeping a re-sync diff-free.
            var byRid = string.CompareOrdinal(a.Rid ?? string.Empty, b.Rid ?? string.Empty);

            return byRid != 0 ? byRid : string.CompareOrdinal(b.Version, a.Version);
        });

        catalog.Plugins.Sort((a, b) =>
        {
            var byName = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

            return byName != 0 ? byName : a.Id.CompareTo(b.Id);
        });
    }
}
