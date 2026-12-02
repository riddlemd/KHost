using KHost.Abstractions.Models;

namespace KHost.Common.Media;

/// <summary>Whether a row is a still rather than something that plays.</summary>
/// <remarks>A still opens no encode, so the host clock alone times it.</remarks>
public static class MediaFormats
{
    private static readonly Dictionary<string, string> _imageContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JPG"] = "image/jpeg",
        ["JPEG"] = "image/jpeg",
        ["PNG"] = "image/png",
        ["GIF"] = "image/gif",
        ["WEBP"] = "image/webp",
        ["BMP"] = "image/bmp",
    };

    /// <summary>How long a still stays up when nothing has said otherwise.</summary>
    public static readonly TimeSpan DefaultImageDuration = TimeSpan.FromSeconds(15);

    /// <summary>Records, and the audio half of a karaoke pair; not readable from the extension.</summary>
    /// <remarks>See <see cref="IsKaraokeTrack(string)"/> for how the two are told apart.</remarks>
    public static readonly IReadOnlyList<string> AudioExtensions =
        [".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".opus", ".wma"];

    /// <summary>Anything with a picture track; a karaoke video and an ad clip are the same formats.</summary>
    /// <remarks>So the importer is told which it is looking at.</remarks>
    public static readonly IReadOnlyList<string> VideoExtensions =
        [".mp4", ".mkv", ".avi", ".flv", ".mov", ".webm", ".m4v"];

    /// <summary>Stills, as leading-dot extensions. The same set <see cref="IsImage"/> answers for.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions =
        [.. _imageContentTypes.Keys.Select(key => "." + key.ToLowerInvariant()).Order()];

    /// <summary>The graphics half of a karaoke pair, and the half that becomes the library row.</summary>
    /// <remarks>Its presence is what proves the pair is karaoke: an .mp3 on its own could be
    /// anything. The audio beside it is found from here at play time, never imported separately.
    /// </remarks>
    public const string KaraokeGraphicsExtension = ".cdg";

    /// <summary>A karaoke pair shipped as one archive: a <c>.cdg</c> and its audio, side by side.</summary>
    /// <remarks>The archive itself is the library row. Nothing can say from the name alone that
    /// it holds a valid pair; that is settled when it is opened.</remarks>
    public const string KaraokeArchiveExtension = ".zip";

    /// <summary>Whether <paramref name="format"/> (an extension, with or without its leading dot) is a still.</summary>
    public static bool IsImage(string? format) => ContentTypeFor(format) is not null;

    /// <summary>Whether <paramref name="filePath"/> is an audio file by its extension, whatever its
    /// case: a record, or the audio half of a karaoke pair.</summary>
    /// <remarks>Says nothing of which; ask <see cref="TypeForFile(string, bool)"/> for that.</remarks>
    public static bool IsAudioFile(string filePath)
        => AudioExtensions.Contains(Path.GetExtension(filePath), StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether this is the graphics half of a pair, which carries no sound of its own.</summary>
    /// <remarks>A loose <c>.cdg</c> only. Ask <see cref="IsCompactDiscGraphics"/> of a library
    /// row, which may be the pair zipped.</remarks>
    public static bool IsGraphicsOnlyKaraoke(string filePath)
        => Path.GetExtension(filePath).Equals(KaraokeGraphicsExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this is a karaoke pair packed into one archive.</summary>
    public static bool IsKaraokeArchive(string filePath)
        => Path.GetExtension(filePath).Equals(KaraokeArchiveExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this is CD+G, loose or zipped: a picture drawn from subcode graphics.</summary>
    /// <remarks>The question to ask of a library row's path. Checking for <c>.cdg</c> alone misses
    /// the zipped pair, whose row names the archive.</remarks>
    public static bool IsCompactDiscGraphics(string filePath)
        => IsGraphicsOnlyKaraoke(filePath) || IsKaraokeArchive(filePath);

    /// <summary>The audio that belongs to a <c>.cdg</c>, or null when it is not beside it.</summary>
    /// <remarks>The graphics carry the words and nothing else, so a <c>.cdg</c> without this is half
    /// a song. Any audio extension counts, and
    /// import and playback must agree on the pair or a <c>.cdg</c> is hidden from import yet plays silent.
    ///
    /// <para>Matched without regard to case, and by directory listing rather than by
    /// <c>File.Exists</c> on a built name: a case-sensitive filesystem has <c>SONG.CDG</c> and
    /// <c>SONG.MP3</c> as a pair that no exact-case lookup ever finds.</para></remarks>
    public static string? FindKaraokeAudio(string graphicsPath)
    {
        if (string.IsNullOrWhiteSpace(graphicsPath)) return null;

        var directory = Path.GetDirectoryName(graphicsPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

        return FindKaraokeAudioAmong(graphicsPath, Directory.EnumerateFiles(directory));
    }

    /// <summary><see cref="FindKaraokeAudio(string)"/> over a listing already read, for asking it
    /// of many files in one folder.</summary>
    /// <param name="graphicsPath">The <c>.cdg</c>.</param>
    /// <param name="siblings">The listing of <paramref name="graphicsPath"/>'s own folder.</param>
    public static string? FindKaraokeAudio(string graphicsPath, SiblingFiles siblings)
    {
        ArgumentNullException.ThrowIfNull(siblings);

        return string.IsNullOrWhiteSpace(graphicsPath)
            ? null
            : FindKaraokeAudioAmong(graphicsPath, siblings.WithStemOf(graphicsPath));
    }

    /// <summary>Which of <paramref name="candidates"/> is the audio for <paramref name="graphicsName"/>,
    /// or null when none is.</summary>
    /// <remarks>The rule <see cref="FindKaraokeAudio(string)"/> applies to a directory, over names alone, so a
    /// listing that is not a directory — an archive's entries, a browser's rows — pairs the same way:
    /// the same stem without regard to case, and any audio extension. Where several qualify, the one
    /// earliest in <see cref="AudioExtensions"/> wins, so the answer never rests on listing order.
    /// Returns the candidate as given.</remarks>
    public static string? FindKaraokeAudioAmong(string graphicsName, IEnumerable<string> candidates)
    {
        var stem = Path.GetFileNameWithoutExtension(graphicsName);
        string? best = null;
        var bestRank = int.MaxValue;

        foreach (var candidate in candidates)
        {
            if (!Path.GetFileNameWithoutExtension(candidate).Equals(stem, StringComparison.OrdinalIgnoreCase))
                continue;

            var rank = IndexOf(AudioExtensions, Path.GetExtension(candidate).ToLowerInvariant());

            if (rank >= 0 && rank < bestRank)
            {
                best = candidate;
                bestRank = rank;
            }
        }

        return best;
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value) return i;
        }

        return -1;
    }

    /// <summary>The graphics that belong to an audio file, or null when none is beside it.</summary>
    /// <remarks>Mirror of <see cref="FindKaraokeAudio(string)"/>: matched by directory listing rather than
    /// <c>File.Exists</c> on a built name, so a case-sensitive filesystem still finds SONG.CDG
    /// beside song.mp3.</remarks>
    public static string? FindKaraokeGraphics(string audioPath)
    {
        if (string.IsNullOrWhiteSpace(audioPath)) return null;

        var directory = Path.GetDirectoryName(audioPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

        return GraphicsAmong(audioPath, Directory.EnumerateFiles(directory));
    }

    /// <summary><see cref="FindKaraokeGraphics(string)"/> over a listing already read, for asking it
    /// of many files in one folder.</summary>
    /// <param name="audioPath">The audio file.</param>
    /// <param name="siblings">The listing of <paramref name="audioPath"/>'s own folder.</param>
    public static string? FindKaraokeGraphics(string audioPath, SiblingFiles siblings)
    {
        ArgumentNullException.ThrowIfNull(siblings);

        return string.IsNullOrWhiteSpace(audioPath) ? null : GraphicsAmong(audioPath, siblings.WithStemOf(audioPath));
    }

    private static string? GraphicsAmong(string audioPath, IEnumerable<string> candidates)
    {
        var stem = Path.GetFileNameWithoutExtension(audioPath);

        foreach (var candidate in candidates)
        {
            if (!Path.GetFileNameWithoutExtension(candidate).Equals(stem, StringComparison.OrdinalIgnoreCase))
                continue;

            if (Path.GetExtension(candidate).Equals(KaraokeGraphicsExtension, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    /// <summary>A .cdg or a zipped pair says so outright; an audio file with a .cdg beside it is the pair's other half.</summary>
    public static bool IsKaraokeTrack(string filePath)
        => IsKaraokeTrack(filePath, static path => FindKaraokeGraphics(path));

    /// <summary><see cref="IsKaraokeTrack(string)"/> over a listing already read.</summary>
    /// <param name="filePath">The file to ask about.</param>
    /// <param name="siblings">The listing of <paramref name="filePath"/>'s own folder.</param>
    public static bool IsKaraokeTrack(string filePath, SiblingFiles siblings)
    {
        ArgumentNullException.ThrowIfNull(siblings);

        return IsKaraokeTrack(filePath, path => FindKaraokeGraphics(path, siblings));
    }

    private static bool IsKaraokeTrack(string filePath, Func<string, string?> findGraphics)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        if (IsCompactDiscGraphics(filePath))
            return true;

        return findGraphics(filePath) is not null;
    }

    /// <summary>What a file is, from its name and what sits beside it: asked, not assumed.</summary>
    /// <param name="filePath">The file to classify; it need not exist.</param>
    /// <param name="videoIsKaraoke">What to call a file with a picture track; a karaoke video and an ad clip are the same formats, so the caller has to say which.</param>
    public static MediaType TypeForFile(string filePath, bool videoIsKaraoke = true)
        => TypeForFile(filePath, videoIsKaraoke, IsKaraokeTrack);

    /// <summary><see cref="TypeForFile(string, bool)"/> over a listing already read, for asking it of
    /// many files in one folder.</summary>
    /// <param name="filePath">The file to classify; it need not exist.</param>
    /// <param name="siblings">The listing of <paramref name="filePath"/>'s own folder.</param>
    /// <param name="videoIsKaraoke">What to call a file with a picture track.</param>
    public static MediaType TypeForFile(string filePath, SiblingFiles siblings, bool videoIsKaraoke = true)
    {
        ArgumentNullException.ThrowIfNull(siblings);

        return TypeForFile(filePath, videoIsKaraoke, path => IsKaraokeTrack(path, siblings));
    }

    private static MediaType TypeForFile(string filePath, bool videoIsKaraoke, Func<string, bool> isKaraokeTrack)
    {
        if (IsImage(Path.GetExtension(filePath)))
            return MediaType.Image;

        // Asked before the audio check, and of the path rather than the extension: the .cdg beside
        // an .mp3 is what makes that .mp3 a backing track, and no extension can say so alone.
        if (isKaraokeTrack(filePath))
            return MediaType.Karaoke;

        if (IsAudioFile(filePath))
            return MediaType.Audio;

        return videoIsKaraoke ? MediaType.Karaoke : MediaType.Video;
    }

    /// <summary>Null for anything that is not a still, which is also the endpoint's refusal.</summary>
    public static string? ContentTypeFor(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return null;

        return _imageContentTypes.GetValueOrDefault(format.Trim().TrimStart('.'));
    }
}
