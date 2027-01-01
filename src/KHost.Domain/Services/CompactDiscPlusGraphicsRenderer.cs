using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Media;
using KHost.Domain.Services.Displays;

namespace KHost.Domain.Services;

/// <summary>Renders a CDG, and owns what a CDG needs before it is worth rendering at all.</summary>
/// <remarks>A <c>.cdg</c> is half a song. The graphics carry the words and nothing else — the sound
/// lives in an audio file of the same name beside it, and the pair is the media. One without the
/// other is an incomplete song, not a quiet one, so it is refused rather than streamed silent.
///
/// <para>The encode is inherited because subcode graphics have to be decoded into a picture and
/// ffmpeg is what does that for every display that cannot draw them. A display that draws them
/// itself (the local screen, at a venue that shows its own background behind a CD+G) gets the audio
/// alone instead, with the disc's bytes in the session for it to fetch (<see cref="IDrawnGraphicsStreamService"/>);
/// every other song keeps the encode exactly as it was.</para>
/// </remarks>
/// <param name="background">Null keeps every song on the encode, as before the choice existed.</param>
/// <param name="drawnGraphics">Null keeps every song on the encode too.</param>
public sealed class CompactDiscPlusGraphicsRenderer(
    IMediaStreamService streams,
    ICdgBackgroundChoice? background = null,
    IDrawnGraphicsStreamService? drawnGraphics = null) : StreamingMediaRenderer(streams)
{
    public override bool CanRender(string filePath) => MediaFormats.IsCompactDiscGraphics(filePath);

    public override async Task<MediaRendition?> RenderAsync(
        MediaRenderRequest request,
        CancellationToken cancellationToken = default)
    {
        // A zipped pair is judged whole here, so a bad zip fails with its own reason before an
        // encode is opened; the audio is found beside the .cdg once it is written out.
        if (MediaFormats.IsKaraokeArchive(request.FilePath))
        {
            KaraokeZip.Validate(request.FilePath);
        }
        else if (MediaFormats.FindKaraokeAudio(request.FilePath) is null)
        {
            // Named, not merely refused: the host can put the file back, and "it played silently"
            // is the one symptom that never points at its own cause.
            throw new KHostException(
                $"“{Path.GetFileName(request.FilePath)}” has no audio beside it, so there is nothing to play.",
                $"A CDG needs an audio file named “{Path.GetFileNameWithoutExtension(request.FilePath)}” beside it, such as an .mp3. Put it back, then try again.",
                "KH-CDG-NO-AUDIO");
        }

        // Decided before any argument is built: the disc's own background is the encode it always was.
        // Only a venue set to show its own background takes the drawn path, and only on a display that
        // draws CD+G itself (the local screen); the default, Cast and burned-in displays keep the encode
        // byte for byte, so 2.8 changes nothing for a venue that did not opt in. The drawn path could
        // take every CD+G on the local screen, with the disc's background left unkeyed: no video encode,
        // sharper pixels, an instant picture seek and one way to draw a disc. It is held back until real
        // discs have been checked (title cards, fine scroll, instruction 28), since the decoder has been
        // proven on synthetic discs only and a gap would then show on every CD+G song, not just opted-in
        // venues. Revisit after 2.8.
        if (drawnGraphics is null || background is null
            || !await background.ShowsVenueAsync(cancellationToken))
            return await base.RenderAsync(request, cancellationToken);

        var session = await drawnGraphics.OpenUnderDrawnGraphicsAsync(
            request.FilePath,
            request.StartOffset,
            request.Pitch,
            request.Tempo,
            request.Mix,
            cancellationToken);

        return new MediaRendition
        {
            Url = session.PlaylistUrl,
            StartOffset = session.StartOffset,
            Tempo = session.Tempo,
            Pitch = session.Pitch,

            // Cut at the playhead, as every encode is.
            SeekableInPlace = false,

            Session = session,
        };
    }
}
