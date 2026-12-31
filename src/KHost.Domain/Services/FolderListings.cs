using System.Collections.Concurrent;
using KHost.Abstractions.Models;
using KHost.Common.Media;

namespace KHost.Domain.Services;

/// <summary>One import's folder listings, each folder read once, shared down the import's own call
/// chain to the probe that pairs a <c>.cdg</c> with its audio.</summary>
/// <remarks>A karaoke library is often one folder of thousands of pairs. Pairing each file by
/// listing its folder again made an import quadratic in the folder's size. The listings are a
/// snapshot: the walk hands over what it read (<see cref="Keep"/>), and a folder it did not cover is
/// read when the import first asks of it. Ambient (<see cref="AsyncLocal{T}"/>) rather than passed,
/// because the probe is reached through the parsing contract, which has nowhere to carry it; outside
/// an import nothing is shared and every ask lists the folder afresh. Safe across threads: the import
/// reads folders off its own thread under a time limit, so a check it gave up on may still be listing
/// while the next file asks.</remarks>
internal sealed class FolderListings
{
    private static readonly AsyncLocal<FolderListings?> _current = new();

    private readonly ConcurrentDictionary<string, SiblingFiles> _byDirectory = new(StringComparer.Ordinal);
    private readonly Func<string, FolderEntries> _read;

    /// <param name="read">How a folder is read; a test counts or fakes the reads here.</param>
    internal FolderListings(Func<string, FolderEntries>? read = null) => _read = read ?? FolderEntries.Read;

    /// <summary>The listings this flow shares, or null outside an import.</summary>
    internal static FolderListings? Current => _current.Value;

    /// <summary>Shares a fresh set of listings with everything this flow calls until disposed.</summary>
    /// <param name="read">How a folder is read; a test counts or fakes the reads here.</param>
    internal static IDisposable Share(Func<string, FolderEntries>? read = null)
    {
        var previous = _current.Value;
        _current.Value = new FolderListings(read);
        return new Restore(previous);
    }

    /// <summary>The audio beside a <c>.cdg</c>, through the shared listing when an import is running.
    /// </summary>
    internal static string? FindKaraokeAudio(string graphicsPath)
        => _current.Value is { } shared
            ? MediaFormats.FindKaraokeAudio(graphicsPath, shared.For(graphicsPath))
            : MediaFormats.FindKaraokeAudio(graphicsPath);

    /// <summary>What a file is, through the shared listing when an import is running.</summary>
    internal static MediaType TypeForFile(string filePath, bool videoIsKaraoke)
        => _current.Value is { } shared
            ? MediaFormats.TypeForFile(filePath, shared.For(filePath), videoIsKaraoke)
            : MediaFormats.TypeForFile(filePath, videoIsKaraoke);

    /// <summary>The listing of <paramref name="path"/>'s folder, read on first ask.</summary>
    /// <remarks>Read outside any lock, so one folder hanging on a dropped share holds up only the asks
    /// of that folder. Two asks of a folder not yet read may both read it; the first kept wins.</remarks>
    internal SiblingFiles For(string path) => _byDirectory.GetOrAdd(DirectoryOf(path), ReadFiles);

    /// <summary>Takes folder listings already read (one list of every file per folder), so asks of
    /// those folders are answered without reading them again.</summary>
    internal void Keep(IEnumerable<IReadOnlyList<string>> listings)
    {
        foreach (var files in listings)
        {
            // Keyed as an ask is: by each file's own folder, however the walk spelled the folder.
            foreach (var folder in files.GroupBy(DirectoryOf))
                _byDirectory.TryAdd(folder.Key, new SiblingFiles(folder));
        }
    }

    private static string DirectoryOf(string path) => Path.GetDirectoryName(path) ?? string.Empty;

    /// <summary>Empty when the folder is blank or not there, as
    /// <see cref="SiblingFiles.InDirectory(string?)"/> is.</summary>
    private SiblingFiles ReadFiles(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return new SiblingFiles([]);

        try
        {
            return new SiblingFiles(_read(directory).Files);
        }
        catch (DirectoryNotFoundException)
        {
            return new SiblingFiles([]);
        }
    }

    private sealed class Restore(FolderListings? previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
