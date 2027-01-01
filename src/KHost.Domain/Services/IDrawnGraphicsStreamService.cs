using KHost.Abstractions.Models;

namespace KHost.Domain.Services;

/// <summary>Opens a CD+G song for a display that draws the disc's graphics itself: the encode carries
/// the companion audio alone, and the <c>.cdg</c> is copied into the session, so the display fetches
/// it from the session's own address and it is swept with the session.</summary>
/// <remarks>Host-only, and so not in Abstractions: only the local screen's page draws a CD+G, and
/// the address of its bytes rides the screen's own wire, never a plugin contract. Implemented by the
/// stream service, so a key, tempo or mix change rebuilds it at the playhead like any encode.</remarks>
public interface IDrawnGraphicsStreamService
{
    /// <summary>As <see cref="Abstractions.Services.IMediaStreamService.OpenAsync"/>, for a CD+G
    /// (loose, or a zipped pair) whose graphics the display draws: no picture is encoded.</summary>
    Task<MediaStreamSession> OpenUnderDrawnGraphicsAsync(
        string filePath,
        TimeSpan startOffset,
        int pitch,
        int tempo,
        AudioMix? mix,
        CancellationToken cancellationToken = default);

    /// <summary>Where the display fetches the graphics it draws over the stream at
    /// <paramref name="streamUrl"/>; null for any stream not opened that way, or already closed.</summary>
    string? GraphicsFor(string streamUrl);
}

/// <summary>Where a CD+G's bytes go in a stream session.</summary>
internal static class DrawnGraphics
{
    /// <summary>The name the graphics are served under: the name a zipped pair is unpacked to.</summary>
    public const string FileName = KaraokeZip.ExtractedStem + Common.Media.MediaFormats.KaraokeGraphicsExtension;

    /// <summary>Puts <paramref name="graphicsPath"/> into the session at <paramref name="directory"/>
    /// under <see cref="FileName"/> and answers that name.</summary>
    /// <remarks>A zipped pair is already there, unpacked by its source; a loose file is copied, never
    /// linked, so the session's sweep can delete it without touching the library.</remarks>
    public static string PlaceInSession(string graphicsPath, string directory)
    {
        var target = Path.Combine(directory, FileName);

        if (!string.Equals(Path.GetFullPath(graphicsPath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(graphicsPath, target, overwrite: true);

        return FileName;
    }
}
