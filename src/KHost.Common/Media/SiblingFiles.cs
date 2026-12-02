namespace KHost.Common.Media;

/// <summary>One folder's files, read once and grouped by name without extension, so pairing many
/// files of one folder lists it once rather than once per file.</summary>
/// <remarks>For the <see cref="MediaFormats"/> overloads that take it. Stems are compared without
/// regard to case, as the pairing rule is. A snapshot: a file added after it was read is not in it.
/// </remarks>
public sealed class SiblingFiles
{
    private readonly ILookup<string, string> _byStem;

    /// <param name="paths">Every file of one folder (more do no harm; only same-stem names are read).</param>
    public SiblingFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _byStem = paths.ToLookup(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Lists <paramref name="directory"/> once; empty when it is blank or not there.</summary>
    public static SiblingFiles InDirectory(string? directory)
        => string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)
            ? new SiblingFiles([])
            : new SiblingFiles(Directory.EnumerateFiles(directory));

    /// <summary>The files sharing <paramref name="path"/>'s name without extension, itself included
    /// when it is listed.</summary>
    public IEnumerable<string> WithStemOf(string path) => _byStem[Path.GetFileNameWithoutExtension(path)];
}
