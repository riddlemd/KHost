using System.Diagnostics;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.FFmpeg;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.MixerHelp;

/// <inheritdoc />
/// <remarks>What the room hears: a file the host opens is read as it is; a song in a provider's own
/// container (KaraFun) is asked for its stems at their default levels, so a lead vocal that is off
/// stays out. A container with no timed words (a CD+G community rip) is skipped. Read before any key
/// or tempo change, which hardly moves the figures.</remarks>
public sealed class FfmpegSongToneReader(
    ILogger<FfmpegSongToneReader> logger,
    IFFmpegService ffmpeg,
    IMediaRendererService renderers,
    IStemStreamService stems,
    IMediaStreamService streams,
    ITimedLyricsService timedLyrics) : ISongToneReader
{
    public async Task<SongTone?> MeasureAsync(Media media, CancellationToken cancellationToken = default)
    {
        if (ffmpeg.Locate(FFmpegTool.FFmpeg) is not { } ffmpegPath)
        {
            logger.LogInformation("Mixer help can't measure '{Title}': FFmpeg is not installed", media.Title);
            return null;
        }

        if (SongLevels.InputsFor(media.FilePath, new DisplayLoad(), _ => null) is { } inputs)
            return await RunAsync(ffmpegPath, inputs, media, cancellationToken);

        // A provider's container with no timed words carries them in its picture: a CD+G rip (a
        // KaraFun community upload). It has no stems, so rendering it would only start a second
        // encode of the song to find nothing to measure.
        if (await timedLyrics.GetTimedLyricsAsync(media.FilePath, cancellationToken) is null)
        {
            logger.LogInformation("Mixer help skips '{Title}': a CD+G song with no separate music track", media.Title);
            return null;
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
                logger.LogInformation("Mixer help can't measure '{Title}': nothing the host can open", media.Title);
                return null;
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

    private async Task<SongTone?> RunAsync(string ffmpegPath, IReadOnlyList<SongLevelsInput> inputs, Media media, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in MixerHelpRules.BuildArguments(inputs)) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");

        // Behind the song's own encode and the screen for the CPU.
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch { /* not every platform lets a process lower another */ }

        await using var kill = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* already gone */ }
        });

        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var log = await process.StandardError.ReadToEndAsync(CancellationToken.None);
        await output;
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            logger.LogWarning("Mixer help could not measure '{Title}': ffmpeg exited {Code}", media.Title, process.ExitCode);
            return null;
        }

        return MixerHelpRules.Parse(log);
    }
}
