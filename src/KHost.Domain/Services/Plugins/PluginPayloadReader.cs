using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using System.IO.Compression;

namespace KHost.Domain.Services.Plugins;

/// <summary>Rules a plugin zip must satisfy, shared by the installer and catalog-sync tool.</summary>
/// <remarks>So the two never drift.</remarks>
public class PluginPayloadReader : IPluginPayloadReader
{
    /// <summary>Bounds a zip that unpacks to fill the disk.</summary>
    public const long MaxExpandedBytes = 256L * 1024 * 1024;

    public PluginPayloadContents Unpack(string zipPath, string destination, Guid? expectedId = null)
        => Read(zipPath, destination, expectedId, requireThisHostsContracts: true);

    public PluginPayloadContents UnpackForCatalog(string zipPath, string destination)
        => Read(zipPath, destination, expectedId: null, requireThisHostsContracts: false);

    private static PluginPayloadContents Read(string zipPath, string destination, Guid? expectedId, bool requireThisHostsContracts)
    {
        Extract(zipPath, destination);

        var root = FindManifestRoot(destination)
            ?? throw new InvalidOperationException($"The download contains no {PluginLoader.ManifestFileName}.");

        return new PluginPayloadContents { Root = root, Manifest = Validate(root, expectedId, requireThisHostsContracts) };
    }

    private static void Extract(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);

        using var archive = ZipFile.OpenRead(zipPath);

        // Every entry is checked before a byte is written: a zip that escapes its destination or
        // expands past the cap must not leave half its contents on disk.
        ZipEntryGuard.EnsureContained(archive, destination, MaxExpandedBytes);

        archive.ExtractToDirectory(destination);
    }

    /// <summary>A release zip commonly wraps its contents in one folder named for the tag.</summary>
    private static string? FindManifestRoot(string extracted)
    {
        if (File.Exists(Path.Combine(extracted, PluginLoader.ManifestFileName)))
            return extracted;

        var children = Directory.GetDirectories(extracted);

        return children.Length == 1 && File.Exists(Path.Combine(children[0], PluginLoader.ManifestFileName))
            ? children[0]
            : null;
    }

    private static PluginManifest Validate(string root, Guid? expectedId, bool requireThisHostsContracts)
    {
        var manifest = PluginLoader.ReadManifest(root)
            ?? throw new InvalidOperationException($"{PluginLoader.ManifestFileName} is empty.");

        if (expectedId is { } expected && manifest.Id != expected)
            throw new InvalidOperationException($"The download declares plugin id {manifest.Id}, but the catalog lists {expected}.");

        // The manifest came off the network and the loader hands EntryAssembly straight to
        // LoadFromAssemblyPath, so a traversing name would load an assembly from outside the folder.
        // A plugin of content alone (themes, sounds) names none; its files are checked as it is found.
        if (!string.IsNullOrWhiteSpace(manifest.EntryAssembly))
        {
            var entryPath = Path.GetFullPath(Path.Combine(root, manifest.EntryAssembly));

            if (!entryPath.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException($"Entry assembly '{manifest.EntryAssembly}' points outside the plugin folder.");

            if (!File.Exists(entryPath))
                throw new InvalidOperationException($"Entry assembly '{manifest.EntryAssembly}' is missing from the download.");
        }
        else if (manifest.Themes.Count == 0 && manifest.Sounds.Count == 0)
            throw new InvalidOperationException("The download has no entry assembly and nothing else to install.");

        // Read only once the entry is known to sit inside the folder, since its .deps.json sits beside it.
        var required = PluginRequirements.ReadFromFolder(root, manifest);

        if (requireThisHostsContracts && ContractsVersion.ThisHost.DescribeRefusal(required, manifest.ApiVersion) is { } refusal)
            throw new InvalidOperationException(refusal);

        if (required is null)
            throw new InvalidOperationException(ContractsVersion.ThisHost.DescribeRefusal(null, manifest.ApiVersion));

        return manifest;
    }
}
