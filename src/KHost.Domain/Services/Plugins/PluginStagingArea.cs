using KHost.Abstractions.Models.Plugins;

namespace KHost.Domain.Services.Plugins;

/// <summary>Holds no state of its own: staging is the folder on disk.</summary>
/// <remarks>Installs are keyed by plugin id; removals by folder name, since two can share an id.</remarks>
public class PluginStagingArea(string pluginsDirectory, string stagingDirectory) : IPluginStagingArea
{
    /// <summary>An installed copy moved aside while its update lands, named <c>.old-&lt;folder&gt;</c>
    /// inside staging (same volume, so the move is a rename and never half done).</summary>
    public const string OldCopyPrefix = ".old-";

    public IReadOnlyList<string> ApplyPending()
    {
        if (!Directory.Exists(stagingDirectory))
            return [];

        var notes = new List<string>();

        // A start that died between moving a copy aside and finishing leaves it here.
        SweepOldCopies(notes);

        var installed = MapInstalled();

        // Removals first: a stage that both removes and reinstalls an id is an update, and the
        // install has to be the one that survives.
        foreach (var marker in Directory.GetFiles(stagingDirectory, "*" + PluginPaths.RemovalSuffix))
        {
            try
            {
                DeleteInstalled(Path.GetFileNameWithoutExtension(marker));

                File.Delete(marker);
            }
            catch (Exception)
            {
                // Runs before there is a logger to tell. The marker stays and retries next start.
            }
        }

        foreach (var staged in Directory.GetDirectories(stagingDirectory))
        {
            var name = Path.GetFileName(staged);

            if (name.StartsWith('.') || !Guid.TryParse(name, out var id))
                continue;

            Install(staged, id, installed.GetValueOrDefault(id, []), notes);
        }

        return notes;
    }

    /// <summary>Moves every old copy aside, moves the update in, and only then deletes the old copies;
    /// if anything fails before the update is in, the old copies go back where they were.</summary>
    private void Install(string staged, Guid id, List<string> installedCopies, List<string> notes)
    {
        // Every copy, not just the first: an id spread across hand-named folders would otherwise
        // outlive the install meant to replace it, showing as a duplicate on the Plugins page.
        var inTheWay = installedCopies.Where(Directory.Exists).ToList();

        // A folder where the update goes with no readable manifest is what a failed delete leaves.
        // Nothing else ever claims it, so it is leftovers, not a plugin: clear it with the old copies.
        var target = Path.Combine(pluginsDirectory, id.ToString());
        if (Directory.Exists(target) && !inTheWay.Contains(target) && IdOf(target) is null)
        {
            inTheWay.Add(target);
            notes.Add($"Cleared leftover files in the plugins folder '{id}' (no manifest) so the plugin could install");
        }

        var movedAside = new List<(string From, string To)>();

        try
        {
            foreach (var directory in inTheWay)
            {
                var aside = OldCopyPath(Path.GetFileName(directory));
                ScratchDirectory.TryDelete(aside);
                BriefFileHolds.Retry(() => Directory.Move(directory, aside));
                movedAside.Add((directory, aside));
            }

            BriefFileHolds.Retry(() => Directory.Move(staged, target));
        }
        catch (Exception ex)
        {
            foreach (var (from, to) in movedAside)
            {
                try
                {
                    BriefFileHolds.Retry(() => Directory.Move(to, from));
                }
                catch (Exception)
                {
                    // Left in staging; the next start's sweep puts it back.
                }
            }

            SetAside(staged, ex.Message);
            return;
        }

        foreach (var (_, aside) in movedAside)
        {
            // A file still held (Windows) keeps part of it; the next start's sweep tries again.
            ScratchDirectory.TryDelete(aside);
            if (Directory.Exists(aside))
                notes.Add($"Could not delete all of the replaced copy of plugin {id} yet; it will be tried again next start");
        }
    }

    private string OldCopyPath(string pluginFolderName)
        => Path.Combine(stagingDirectory, OldCopyPrefix + pluginFolderName);

    /// <summary>A copy still set aside is put back when its plugin is installed nowhere (the start that
    /// moved it never finished) and its folder is free; otherwise it is deleted.</summary>
    private void SweepOldCopies(List<string> notes)
    {
        foreach (var aside in Directory.GetDirectories(stagingDirectory, OldCopyPrefix + "*"))
        {
            var folder = Path.GetFileName(aside)[OldCopyPrefix.Length..];

            try
            {
                if (IdOf(aside) is { } id && !MapInstalled().ContainsKey(id)
                    && InstalledPath(folder) is { } original && !Path.Exists(original))
                {
                    BriefFileHolds.Retry(() => Directory.Move(aside, original));
                    notes.Add($"Put plugin folder '{folder}' back: the update meant to replace it never finished");
                    continue;
                }
            }
            catch (Exception)
            {
                // Falls through to deleting it.
            }

            ScratchDirectory.TryDelete(aside);
        }
    }

    public PluginStagingState Read()
    {
        if (!Directory.Exists(stagingDirectory))
            return PluginStagingState.Empty;

        var installs = new HashSet<Guid>();
        var removals = new HashSet<string>(StringComparer.Ordinal);
        var failures = new Dictionary<Guid, string>();

        foreach (var directory in Directory.GetDirectories(stagingDirectory))
        {
            var name = Path.GetFileName(directory);

            if (name.StartsWith('.'))
                continue;

            if (name.EndsWith(PluginPaths.FailureSuffix, StringComparison.OrdinalIgnoreCase))
            {
                if (Guid.TryParse(Path.GetFileNameWithoutExtension(name), out var failedId))
                    failures[failedId] = ReadFailure(directory);
            }
            else if (Guid.TryParse(name, out var id))
            {
                installs.Add(id);
            }
        }

        foreach (var marker in Directory.GetFiles(stagingDirectory, "*" + PluginPaths.RemovalSuffix))
        {
            var folder = Path.GetFileNameWithoutExtension(marker);

            if (!string.IsNullOrEmpty(folder))
                removals.Add(folder);
        }

        return new PluginStagingState { Installs = installs, Removals = removals, Failures = failures };
    }

    public string WorkPathFor(Guid pluginId)
        => Path.Combine(stagingDirectory, PluginPaths.WorkFolderName, pluginId.ToString());

    public void Stage(string payloadRoot, Guid pluginId)
    {
        var target = StagedPath(pluginId);

        Directory.CreateDirectory(stagingDirectory);
        ScratchDirectory.TryDelete(target);
        ScratchDirectory.TryDelete(target + PluginPaths.FailureSuffix);

        BriefFileHolds.Retry(() => Directory.Move(payloadRoot, target));

        // A removal left pending for any copy of this id would undo what was just staged.
        ClearRemovalsFor(pluginId);
    }

    public void MarkForRemoval(string pluginFolderName)
    {
        if (InstalledPath(pluginFolderName) is not { } directory)
            return;

        Directory.CreateDirectory(stagingDirectory);

        // Removing a copy while an install of the same id is staged would put it straight back.
        if (IdOf(directory) is { } id)
            ScratchDirectory.TryDelete(StagedPath(id));

        File.WriteAllText(RemovalMarkerPath(pluginFolderName)!, string.Empty);
    }

    public void Clear(Guid pluginId)
    {
        ScratchDirectory.TryDelete(StagedPath(pluginId));
        ScratchDirectory.TryDelete(StagedPath(pluginId) + PluginPaths.FailureSuffix);

        ClearRemovalsFor(pluginId);
    }

    public void ClearRemoval(string pluginFolderName)
    {
        if (RemovalMarkerPath(pluginFolderName) is { } marker && File.Exists(marker))
            File.Delete(marker);
    }

    private string StagedPath(Guid pluginId) => Path.Combine(stagingDirectory, pluginId.ToString());

    private string? RemovalMarkerPath(string pluginFolderName)
        => InstalledPath(pluginFolderName) is null
            ? null
            : Path.Combine(stagingDirectory, pluginFolderName + PluginPaths.RemovalSuffix);

    /// <summary>Where a marker's folder name sits under plugins/, or null if it resolves outside.</summary>
    /// <remarks>A corrupt or hostile name must never delete elsewhere.</remarks>
    private string? InstalledPath(string pluginFolderName)
    {
        if (string.IsNullOrWhiteSpace(pluginFolderName))
            return null;

        var root = Path.GetFullPath(pluginsDirectory);

        string candidate;

        try
        {
            candidate = Path.GetFullPath(Path.Combine(root, pluginFolderName));
        }
        catch (Exception)
        {
            return null;
        }

        return Path.GetDirectoryName(candidate) == root ? candidate : null;
    }

    /// <summary>The Available tab knows an id and not a folder, so undoing a removal from there
    /// undoes it for every copy the id is installed under.</summary>
    private void ClearRemovalsFor(Guid pluginId)
    {
        foreach (var directory in MapInstalled().GetValueOrDefault(pluginId, []))
            ClearRemoval(Path.GetFileName(directory));
    }

    // Folder names under plugins/ are the hosts to choose, so an id resolves only through the manifest.
    // Two folders may carry one id; the Plugins page reports it and a host removes the one it wants gone.
    private Dictionary<Guid, List<string>> MapInstalled()
    {
        var map = new Dictionary<Guid, List<string>>();

        if (!Directory.Exists(pluginsDirectory))
        {
            Directory.CreateDirectory(pluginsDirectory);
            return map;
        }

        foreach (var directory in Directory.GetDirectories(pluginsDirectory))
        {
            if (IdOf(directory) is not { } id)
                continue;

            if (!map.TryGetValue(id, out var directories))
                map[id] = directories = [];

            directories.Add(directory);
        }

        return map;
    }

    private static Guid? IdOf(string pluginDirectory)
    {
        if (!File.Exists(Path.Combine(pluginDirectory, PluginLoader.ManifestFileName)))
            return null;

        try
        {
            return PluginLoader.ReadManifest(pluginDirectory)?.Id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void DeleteInstalled(string pluginFolderName)
    {
        if (InstalledPath(pluginFolderName) is not { } directory || !Directory.Exists(directory))
            return;

        BriefFileHolds.Retry(() => Directory.Delete(directory, recursive: true));
    }

    private static void SetAside(string stagedDirectory, string error)
    {
        try
        {
            var failedDirectory = stagedDirectory + PluginPaths.FailureSuffix;

            if (Directory.Exists(failedDirectory))
                BriefFileHolds.Retry(() => Directory.Delete(failedDirectory, recursive: true));

            BriefFileHolds.Retry(() => Directory.Move(stagedDirectory, failedDirectory));
            File.WriteAllText(Path.Combine(failedDirectory, PluginPaths.FailureFileName), error);
        }
        catch (Exception)
        {
            // A staging folder that cannot even be renamed is the host's to clear by hand.
        }
    }

    private static string ReadFailure(string failedDirectory)
    {
        try
        {
            var path = Path.Combine(failedDirectory, PluginPaths.FailureFileName);

            return File.Exists(path) ? File.ReadAllText(path).Trim() : "Install failed.";
        }
        catch (Exception)
        {
            return "Install failed.";
        }
    }
}
