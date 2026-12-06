using System.Diagnostics;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.MixerHelp;
using KHost.Domain.Services.ShortMode;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace KHost.IntegrationTests.Domain.Services.ShortMode;

/// <summary>The background ffmpeg runs behind short mode and mixer help, on real ffmpeg: what they
/// read off a tone whose length and level are known, and how they fail.</summary>
public class BackgroundFfmpegReadTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-background-ffmpeg-{Guid.NewGuid():n}");

    public BackgroundFfmpegReadTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [RequiresFfmpegFact]
    public async Task Decoder_ATone_IsMonoAtTheAnalysisRate()
    {
        var tone = await ToneAsync("tone.wav", seconds: 2);

        var samples = await new FfmpegBackingTrackDecoder(new PathFFmpeg()).DecodeAsync(tone);

        Assert.InRange(samples.Length, 2 * BarAnalysis.SampleRate - 100, 2 * BarAnalysis.SampleRate + 100);
        Assert.InRange(samples.Max(), 0.3f, 1f);
    }

    [RequiresFfmpegFact]
    public async Task Decoder_NothingToRead_SaysWhy()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new FfmpegBackingTrackDecoder(new PathFFmpeg()).DecodeAsync(Path.Combine(_directory, "missing.ogg")));

        Assert.Contains("could not decode", error.Message);
    }

    [RequiresFfmpegFact]
    public async Task Decoder_Cancelled_Stops()
    {
        var tone = await ToneAsync("long.wav", seconds: 60);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new FfmpegBackingTrackDecoder(new PathFFmpeg()).DecodeAsync(tone, new CancellationToken(canceled: true)));
    }

    [RequiresFfmpegFact]
    public async Task ToneReader_AFile_IsMeasured()
    {
        var tone = await ToneAsync("tone.mp3", seconds: 4);

        var measured = await Reader().MeasureAsync(new Media { Title = "Tone", FilePath = tone });

        Assert.NotNull(measured);
        Assert.InRange(measured!.Lufs, -20, 0);
    }

    [RequiresFfmpegFact]
    public async Task ToneReader_NothingToRead_IsNull()
    {
        Assert.Null(await Reader().MeasureAsync(new Media { Title = "Gone", FilePath = Path.Combine(_directory, "gone.mp3") }));
    }

    /// <summary>For a file the host opens itself, which never reaches the renderer.</summary>
    private static FfmpegSongToneReader Reader() => new(
        NullLogger<FfmpegSongToneReader>.Instance, new PathFFmpeg(), Substitute.For<IMediaRendererService>(),
        Substitute.For<IStemStreamService>(), Substitute.For<IMediaStreamService>(), Substitute.For<ITimedLyricsService>());

    /// <summary>A 440 Hz sine at half scale, stereo at 44.1 kHz, so the decoder has to fold and resample it.</summary>
    private async Task<string> ToneAsync(string name, int seconds)
    {
        var path = Path.Combine(_directory, name);

        using var process = Process.Start(new ProcessStartInfo("ffmpeg")
        {
            ArgumentList =
            {
                "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi",
                "-i", $"aevalsrc='0.5*sin(2*PI*440*t)|0.5*sin(2*PI*440*t)':s=44100:d={seconds}", path,
            },
            UseShellExecute = false,
            RedirectStandardError = true,
        })!;

        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"ffmpeg failed building the tone:\n{error}");

        return path;
    }
}
