using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.VideoEncoding;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.SilentIntros;

/// <inheritdoc />
/// <remarks>Reads what the room hears, as mixer help does: a file the host opens as it is; a song in
/// a provider's own container (KaraFun) through its stems at their default levels. A container with
/// no timed words (a CD+G community rip) has no stems to read and answers zero, so it plays from the
/// top as before.</remarks>
public sealed class FfmpegSilentIntroReader(
    ILogger<FfmpegSilentIntroReader> logger,
    IFFmpegService ffmpeg,
    IMediaRendererService renderers,
    IStemStreamService stems,
    IMediaStreamService streams,
    ITimedLyricsService timedLyrics) : ISilentIntroReader
{
    public async Task<double?> SoundStartsAtAsync(Media media, CancellationToken cancellationToken = default)
    {
        if (ffmpeg.Locate(FFmpegTool.FFmpeg) is not { } ffmpegPath)
            throw new InvalidOperationException("FFmpeg is not installed.");

        if (SongLevels.InputsFor(media.FilePath, new DisplayLoad(), _ => null) is { } inputs)
            return await RunAsync(ffmpegPath, inputs, media, cancellationToken);

        if (await timedLyrics.GetTimedLyricsAsync(media.FilePath, cancellationToken) is null)
        {
            logger.LogInformation("Silent intro: '{Title}' has no separate music track to read; it plays from the top", media.Title);
            return 0;
        }

        var rendition = await renderers.RenderAsync(new MediaRenderRequest
        {
            FilePath = media.FilePath,
            Target = new RenderTarget { MixesStems = true },
        }, cancellationToken);

        try
        {
            var stemInputs = SongLevels.InputsFor(media.FilePath, new DisplayLoad { Stems = rendition.Stems }, url =>
            {
                try { return stems.ResolveStemInput(url); }
                catch (InvalidOperationException) { return null; }
            });

            if (rendition.Stems.Count == 0 || stemInputs is null)
            {
                logger.LogInformation("Silent intro: nothing in '{Title}' the host can open; it plays from the top", media.Title);
                return 0;
            }

            return await RunAsync(ffmpegPath, stemInputs, media, cancellationToken);
        }
        finally
        {
            if (rendition.Session is { } session)
            {
                try { await streams.CloseAsync(session.Id); }
                catch (Exception ex) { logger.LogWarning(ex, "Failed to close media stream {SessionId}", session.Id); }
            }
        }
    }

    private static async Task<double?> RunAsync(string ffmpegPath, IReadOnlyList<SongLevelsInput> inputs, Media media, CancellationToken cancellationToken)
    {
        // Behind the song's own encode and the screen for the CPU.
        var run = await FfmpegProcessRunner.RunInBackgroundAsync(ffmpegPath, SilentIntroRules.BuildArguments(inputs), cancellationToken);

        if (run.ExitCode != 0)
            throw new IOException($"ffmpeg exited {run.ExitCode} reading '{media.Title}'.");

        return SilentIntroRules.SoundStartsAt(run.Error);
    }
}
