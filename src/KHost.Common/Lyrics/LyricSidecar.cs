using KHost.Common.Media;

namespace KHost.Common.Lyrics;

/// <summary>Finds the lyrics file a plugin reads beside a song (<c>song.mp3</c> + <c>song.lrc</c>) and
/// reads it, by the one rule every such plugin needs.</summary>
/// <remarks>
/// <para>Asked from <see cref="Abstractions.Services.ITimedLyricsProvider.CanProvide"/>, which the host
/// asks of every song it reads words for, many times a song and of every plugin that does not claim
/// it. So the cheap question comes first: one file check per extension. The folder is listed only on
/// a case-sensitive disk (Linux), and only when no exact name matched.</para>
/// <para>Only a plain audio or video file has a lyrics file of its own. A CD+G song's words are its
/// picture, so a lyrics file beside one, or beside the audio half of an MP3+G pair, is not offered:
/// drawing it would show the words twice.</para>
/// </remarks>
public static class LyricSidecar
{
    /// <summary>A lyrics file runs to tens of kilobytes; past this a plugin reading one is reading
    /// something else. What <see cref="ReadAsync"/> reads up to when given no limit: 1 MiB.</summary>
    // A property, not a const: a const is copied into every plugin built against it.
    public static long DefaultLargestBytes { get; } = 1024 * 1024;

    private static readonly HashSet<string> PlainMedia = new(
        MediaFormats.AudioExtensions.Concat(MediaFormats.VideoExtensions),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>The lyrics file beside <paramref name="mediaPath"/> with the first of
    /// <paramref name="extensions"/> present, or null.</summary>
    /// <param name="mediaPath">The song: a plain audio or video file. Anything else (a <c>.cdg</c>, a
    /// zipped pair, another plugin's container) has none.</param>
    /// <param name="extensions">Extensions, most preferred first (<c>".ass", ".ssa"</c>); one given
    /// without its leading dot gets one.</param>
    /// <returns>Null as well when the song is the audio half of an MP3+G pair. Never throws for a
    /// file-system reason.</returns>
    public static string? Find(string mediaPath, params IReadOnlyList<string> extensions)
        => Find(mediaPath, OperatingSystem.IsLinux(), extensions);

    /// <summary><see cref="Find(string, IReadOnlyList{string})"/> with the disk's case rule given, so
    /// both rules can be tested on any machine.</summary>
    /// <param name="mediaPath">As for <see cref="Find(string, IReadOnlyList{string})"/>.</param>
    /// <param name="caseSensitiveDisk">True where <c>Song.LRC</c> and <c>Song.lrc</c> are two files.</param>
    /// <param name="extensions">As for <see cref="Find(string, IReadOnlyList{string})"/>.</param>
    internal static string? Find(string mediaPath, bool caseSensitiveDisk, params IReadOnlyList<string> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);

        if (string.IsNullOrWhiteSpace(mediaPath) || !PlainMedia.Contains(Path.GetExtension(mediaPath)))
            return null;

        // The listing compares against Path.GetExtension, which keeps the dot.
        extensions = [.. extensions.Select(e => e.StartsWith('.') ? e : "." + e)];

        var found = Beside(mediaPath, caseSensitiveDisk, extensions);
        if (found is null) return null;

        // Asked only once a lyrics file is there: most songs have none, and the rest pay one check.
        return Beside(mediaPath, caseSensitiveDisk, [MediaFormats.KaraokeGraphicsExtension]) is null ? found : null;
    }

    /// <summary>Reads <paramref name="path"/> whole, or null when it is empty, missing (gone by the
    /// time it is read included) or larger than <paramref name="largestBytes"/>.</summary>
    /// <param name="path">The lyrics file, usually what <see cref="Find(string, IReadOnlyList{string})"/> gave.</param>
    /// <param name="largestBytes">The largest file read; null for <see cref="DefaultLargestBytes"/> (1 MiB).</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <remarks>The size is checked before anything is read, so a stray large file never lands in
    /// memory. Turn the bytes into text with <see cref="LyricText.Decode"/>, or hand them to a parser
    /// that reads its own declared encoding (XML).</remarks>
    /// <exception cref="UnauthorizedAccessException">The file is there but may not be read.</exception>
    /// <exception cref="IOException">The file is there but could not be read now, for example while
    /// another program holds it open on Windows.</exception>
    public static async Task<byte[]?> ReadAsync(string path, long? largestBytes = null, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > (largestBytes ?? DefaultLargestBytes)) return null;

        try { return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static string? Beside(string mediaPath, bool caseSensitiveDisk, IReadOnlyList<string> extensions)
    {
        foreach (var extension in extensions)
        {
            var exact = Path.ChangeExtension(mediaPath, extension);
            if (File.Exists(exact)) return exact;
        }

        // Windows and macOS disks already match a name in any case.
        if (!caseSensitiveDisk) return null;

        var directory = Path.GetDirectoryName(mediaPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

        // The name is compared, never used as a search pattern: a song called "Why?" would otherwise
        // match "Whys.lrc".
        var stem = Path.GetFileNameWithoutExtension(mediaPath);
        List<string> siblings;
        try
        {
            siblings = Directory.EnumerateFiles(directory)
                .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        // A folder that can be entered but not listed, or that went away: no lyrics file, as on any disk.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        foreach (var extension in extensions)
        {
            var match = siblings.FirstOrDefault(f => string.Equals(Path.GetExtension(f), extension, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return null;
    }
}
