using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.VideoEncoding;

namespace KHost.Domain.Services.ShortMode;

/// <summary>Decodes with the same ffmpeg the songs play through.</summary>
public sealed class FfmpegBackingTrackDecoder(IFFmpegService ffmpeg) : IBackingTrackDecoder
{
    public async Task<float[]> DecodeAsync(string input, CancellationToken cancellationToken = default)
    {
        var path = ffmpeg.Locate(FFmpegTool.FFmpeg) ?? throw new InvalidOperationException("FFmpeg is not installed.");

        // One thread: this runs beside a song's own encode and must never be what slows it.
        var run = await FfmpegProcessRunner.RunInBackgroundAsync(path,
        [
            "-hide_banner", "-nostdin", "-loglevel", "error", "-threads", "1",
            "-vn", "-i", input, "-ac", "1", "-ar", BarAnalysis.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-f", "f32le", "pipe:1",
        ], async (stdout, token) =>
        {
            var read = new MemoryStream();
            await stdout.CopyToAsync(read, token);
            return read;
        }, cancellationToken);

        using var pcm = run.Output;

        if (run.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg could not decode the backing track: {run.Error.Trim()}");

        var samples = new float[pcm.Length / sizeof(float)];
        Buffer.BlockCopy(pcm.GetBuffer(), 0, samples, 0, samples.Length * sizeof(float));
        return samples;
    }
}
