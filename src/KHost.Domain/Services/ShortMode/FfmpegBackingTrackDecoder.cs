using System.Diagnostics;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.Domain.Services.ShortMode;

/// <summary>Decodes with the same ffmpeg the songs play through.</summary>
public sealed class FfmpegBackingTrackDecoder(IFFmpegService ffmpeg) : IBackingTrackDecoder
{
    public async Task<float[]> DecodeAsync(string input, CancellationToken cancellationToken = default)
    {
        var path = ffmpeg.Locate(FFmpegTool.FFmpeg) ?? throw new InvalidOperationException("FFmpeg is not installed.");

        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        // One thread: this runs beside a song's own encode and must never be what slows it.
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-nostdin", "-loglevel", "error", "-threads", "1",
                     "-vn", "-i", input, "-ac", "1", "-ar", BarAnalysis.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "-f", "f32le", "pipe:1",
                 })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");

        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch { /* not every platform lets a process lower another */ }

        await using var kill = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* already gone */ }
        });

        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var pcm = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(pcm, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg could not decode the backing track: {(await errors).Trim()}");

        var samples = new float[pcm.Length / sizeof(float)];
        Buffer.BlockCopy(pcm.GetBuffer(), 0, samples, 0, samples.Length * sizeof(float));
        return samples;
    }
}
