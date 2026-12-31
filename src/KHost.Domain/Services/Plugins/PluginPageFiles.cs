using KHost.Abstractions.Models.Plugins;

namespace KHost.Domain.Services.Plugins;

/// <summary>The one rule for which files of a plugin's page folder the host serves, asked at discovery (is the
/// page fit to offer?) and on every request (which file is this?).</summary>
/// <remarks>A request names a file, so everything here assumes the name is hostile: only plain names
/// (letters, digits, <c>.</c>, <c>_</c>, <c>-</c>, never a leading dot) joined by <c>/</c>, a type in
/// <see cref="PluginPage.ContentTypes"/>, inside the page folder after the path is resolved, no symbolic link
/// on the way, and no larger than the whole folder may be.</remarks>
public static class PluginPageFiles
{
    /// <summary>The deepest a page folder may nest, and the most files it may hold: discovery walks the whole
    /// folder at every start.</summary>
    internal const int MaxDepth = 8;
    internal const int MaxFiles = 2000;

    /// <summary>The served type of <paramref name="path"/>, or null for one the host never serves.</summary>
    public static string? ContentTypeFor(string path)
        => PluginPage.ContentTypes.GetValueOrDefault(Path.GetExtension(path));

    /// <summary>Whether <paramref name="relativePath"/> is a name the host would ever serve: plain segments joined
    /// by forward slashes, ending in a served type. Says nothing of whether the file is there.</summary>
    public static bool IsServableName(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || relativePath.Length > 512) return false;

        var segments = relativePath.Split('/');
        return segments.Length <= MaxDepth
               && segments.All(IsPlainSegment)
               && ContentTypeFor(relativePath) is not null;
    }

    /// <summary>The file in <paramref name="page"/>'s folder that <paramref name="relativePath"/> names, or null
    /// when the name is not one the host serves, leaves the folder, passes through a symbolic link, is missing
    /// or is larger than a whole page may be.</summary>
    public static string? Resolve(PluginPage page, string? relativePath)
    {
        if (!IsServableName(relativePath)) return null;

        var root = Path.GetFullPath(page.Folder);
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, relativePath!.Replace('/', Path.DirectorySeparatorChar)));

        // The segments are plain already; this holds even if they were not.
        if (!path.StartsWith(rootWithSeparator, StringComparison.Ordinal)) return null;

        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > PluginPage.MaxTotalBytes) return null;

            // A link anywhere from the page folder down would serve whatever it points at.
            FileSystemInfo step = file;
            while (true)
            {
                if (IsLink(step)) return null;
                var parent = Parent(step);
                if (parent is null) return null;
                if (string.Equals(Path.TrimEndingDirectorySeparator(parent.FullName), Path.TrimEndingDirectorySeparator(root), StringComparison.Ordinal))
                    return IsLink(parent) ? null : path;
                step = parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What a page folder holds: the size of every file the host would serve, the files it never will
    /// (by relative name), and the first symbolic link met, if any. Null when the folder is too deep or holds
    /// too many files to walk.</summary>
    internal static FolderSurvey? Survey(string folder)
    {
        var survey = new FolderSurvey();
        var files = 0;

        bool Walk(DirectoryInfo directory, string prefix, int depth)
        {
            if (depth > MaxDepth) return false;

            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                var name = prefix + entry.Name;

                if (IsLink(entry))
                {
                    survey.Link ??= name;
                    continue;
                }

                if (entry is DirectoryInfo child)
                {
                    if (!Walk(child, name + "/", depth + 1)) return false;
                    continue;
                }

                if (++files > MaxFiles) return false;

                if (IsServableName(name))
                    survey.ServedBytes += ((FileInfo)entry).Length;
                else
                    survey.NeverServed.Add(name);
            }

            return true;
        }

        return Walk(new DirectoryInfo(folder), "", 1) ? survey : null;
    }

    private static bool IsPlainSegment(string segment)
        => segment.Length is > 0 and <= 128
           && segment[0] != '.'
           && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    internal static bool IsLink(FileSystemInfo info)
        => info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null;

    private static FileSystemInfo? Parent(FileSystemInfo info) => info switch
    {
        FileInfo file => file.Directory,
        DirectoryInfo directory => directory.Parent,
        _ => null,
    };

    internal sealed class FolderSurvey
    {
        public long ServedBytes { get; set; }
        public List<string> NeverServed { get; } = [];
        public string? Link { get; set; }
    }
}
