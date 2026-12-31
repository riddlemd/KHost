using System.IO.Enumeration;

namespace KHost.Domain.Services;

/// <summary>One read of a folder: its files and the subfolders worth walking into, taken in a single
/// pass.</summary>
/// <remarks>An import reads each folder through here once (the walk, or the first ask of a folder the
/// walk did not cover) and shares what it read, so a slow share is waited on once per folder. Files are
/// named as <see cref="Directory.GetFiles(string)"/> names them and subfolders as
/// <see cref="FileSystemInfo.FullName"/> does, in the order the drive lists them.</remarks>
/// <param name="Files">Every file of the folder, hidden and system files included, whatever its
/// extension.</param>
/// <param name="Subfolders">The folder's subfolders, without links: a link back up the tree would be a
/// loop.</param>
internal sealed record FolderEntries(IReadOnlyList<string> Files, IReadOnlyList<string> Subfolders)
{
    /// <summary>What <see cref="Directory.GetFiles(string)"/> and
    /// <see cref="DirectoryInfo.GetDirectories()"/> list: nothing skipped for its attributes, and an
    /// unreadable folder throws rather than reading as empty.</summary>
    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        MatchType = MatchType.Win32,
        RecurseSubdirectories = false,
    };

    /// <summary>Lists <paramref name="folder"/> once.</summary>
    /// <exception cref="DirectoryNotFoundException">The folder is not there.</exception>
    /// <exception cref="IOException">The folder could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder may not be read.</exception>
    internal static FolderEntries Read(string folder)
    {
        var files = new List<string>();
        var subfolders = new List<string>();

        var entries = new FileSystemEnumerable<(string Path, bool IsFolder)>(
            folder,
            static (ref entry) => entry.IsDirectory
                ? (entry.ToFullPath(), true)
                : (entry.ToSpecifiedFullPath(), false),
            Everything)
        {
            ShouldIncludePredicate = static (ref entry) =>
                !entry.IsDirectory || !entry.Attributes.HasFlag(FileAttributes.ReparsePoint),
        };

        // Read to the end before anything is handed back, so a folder that fails half way gives
        // nothing rather than half a listing.
        foreach (var (path, isFolder) in entries)
            (isFolder ? subfolders : files).Add(path);

        return new FolderEntries(files, subfolders);
    }
}
