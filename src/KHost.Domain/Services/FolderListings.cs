using KHost.Abstractions.Models;
using KHost.Common.Media;

namespace KHost.Domain.Services;

/// <summary>One import's folder listings, each folder read once, shared down the import's own call
/// chain to the probe that pairs a <c>.cdg</c> with its audio.</summary>
/// <remarks>A karaoke library is often one folder of thousands of pairs. Pairing each file by
/// listing its folder again made an import quadratic in the folder's size. The listings are a
/// snapshot taken when the import first asks of a folder, which is what the import is working from
/// anyway. Ambient (<see cref="AsyncLocal{T}"/>) rather than passed, because the probe is reached
/// through the parsing contract, which has nowhere to carry it; outside an import nothing is shared
/// and every ask lists the folder afresh. Used by one flow at a time, so it takes no lock.</remarks>
internal sealed class FolderListings
{
    private static readonly AsyncLocal<FolderListings?> _current = new();

    private readonly Dictionary<string, SiblingFiles> _byDirectory = new(StringComparer.Ordinal);

    /// <summary>Shares a fresh set of listings with everything this flow calls until disposed.</summary>
    internal static IDisposable Share()
    {
        var previous = _current.Value;
        _current.Value = new FolderListings();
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
    internal SiblingFiles For(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? string.Empty;

        if (!_byDirectory.TryGetValue(directory, out var siblings))
            _byDirectory[directory] = siblings = SiblingFiles.InDirectory(directory);

        return siblings;
    }

    private sealed class Restore(FolderListings? previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
