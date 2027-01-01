using System.Diagnostics;
using System.IO.Compression;
using KHost.Domain.Services;
using KHost.Domain.Services.VideoEncoding;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.Domain.Services;

/// <summary>A CD+G opened for a display that draws the disc itself (the local screen at a venue showing
/// its own background behind one): a real audio-only stream of the companion, and the disc's bytes
/// served from the same session, swept with it.</summary>
/// <remarks>Drives real ffmpeg, and skips where it is not installed.</remarks>
public sealed class HlsMediaStreamServiceDrawnGraphicsTests : IDisposable
{
    private readonly string _workingDirectory =
        Path.Combine(Path.GetTempPath(), $"khost-drawn-graphics-tests-{Guid.NewGuid():n}");

    private readonly HlsMediaStreamService _service;

    public HlsMediaStreamServiceDrawnGraphicsTests()
        => _service = new HlsMediaStreamService(
            NullLogger<HlsMediaStreamService>.Instance,
            new TestOptionsMonitor<HlsMediaStreamService.ServiceOptions>(new HlsMediaStreamService.ServiceOptions
            {
                BaseAddress = "http://host:5251/",
                WorkingDirectory = Path.Combine(_workingDirectory, "streams"),
            }),
            // The zipped pair's source, as the host registers it.
            new PlayableMediaSourceService(NullLogger<PlayableMediaSourceService>.Instance, [new ZippedKaraokeSource()]),
            TimeProvider.System,
            new PathFFmpeg(),
            new SoftwareOnly());

    [RequiresFfmpegFact]
    public async Task OpenUnderDrawnGraphicsAsync_ALoosePair_ServesTheAudioAloneAndTheDisc()
    {
        var cdg = await CreateCdgPairAsync("Loose Song", seconds: 4);

        var session = await _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.Zero, 0, 0, null);

        await AssertServesAsync(session, await File.ReadAllBytesAsync(cdg));
    }

    [RequiresFfmpegFact]
    public async Task OpenUnderDrawnGraphicsAsync_AZippedPair_ServesTheAudioAloneAndTheDiscFromInsideIt()
    {
        var cdg = await CreateCdgPairAsync("Zipped Song", seconds: 4);
        var bytes = await File.ReadAllBytesAsync(cdg);
        var zip = Path.Combine(_workingDirectory, "Zipped Song.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(cdg, "Zipped Song.cdg");
            archive.CreateEntryFromFile(Path.ChangeExtension(cdg, ".mp3"), "Zipped Song.mp3");
        }
        File.Delete(cdg);
        File.Delete(Path.ChangeExtension(cdg, ".mp3"));

        var session = await _service.OpenUnderDrawnGraphicsAsync(zip, TimeSpan.Zero, 0, 0, null);

        await AssertServesAsync(session, bytes);
    }

    /// <summary>The disc goes with the session: nothing of the song outlives it.</summary>
    [RequiresFfmpegFact]
    public async Task CloseAsync_SweepsTheDiscWithTheStream()
    {
        var cdg = await CreateCdgPairAsync("Swept Song", seconds: 3);
        var session = await _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.Zero, 0, 0, null);
        var served = _service.ResolveArtifact(session.Id, "karaoke.cdg")!;

        await _service.CloseAsync(session.Id);

        Assert.Null(_service.GraphicsFor(session.PlaylistUrl!));
        Assert.Null(_service.ResolveArtifact(session.Id, "karaoke.cdg"));
        Assert.False(File.Exists(served));
        Assert.True(File.Exists(cdg), "the library's own disc is untouched");
    }

    /// <summary>Today's encode of the same pair still carries the picture: only the drawn path drops it.</summary>
    [RequiresFfmpegFact]
    public async Task OpenAsync_TheSamePair_StillEncodesThePicture_AndDrawsNothing()
    {
        var cdg = await CreateCdgPairAsync("Encoded Song", seconds: 3);

        var session = await _service.OpenAsync(cdg);

        Assert.Null(_service.GraphicsFor(session.PlaylistUrl!));
        var playlist = await WaitForCompletePlaylistAsync(session.Id);
        Assert.Contains("video", await StreamTypesAsync(playlist));
    }

    private async Task AssertServesAsync(KHost.Abstractions.Models.MediaStreamSession session, byte[] disc)
    {
        // Where the screen fetches the disc: the session's own address, under the name it is served by.
        var graphicsUrl = _service.GraphicsFor(session.PlaylistUrl!);
        Assert.Equal($"http://host:5251/media/{session.Id}/karaoke.cdg", graphicsUrl);
        Assert.Equal(disc, await File.ReadAllBytesAsync(_service.ResolveArtifact(session.Id, "karaoke.cdg")!));

        var playlist = await WaitForCompletePlaylistAsync(session.Id);
        Assert.Equal(["audio"], await StreamTypesAsync(playlist));
    }

    private async Task<string> WaitForCompletePlaylistAsync(string sessionId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            if (_service.ResolveArtifact(sessionId, "stream.m3u8") is { } path)
            {
                try
                {
                    if ((await File.ReadAllTextAsync(path)).Contains("#EXT-X-ENDLIST", StringComparison.Ordinal)) return path;
                }
                catch (IOException)
                {
                    // ffmpeg is mid-rewrite; the next poll gets a whole file.
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"ffmpeg never finished the playlist for session {sessionId}");
    }

    /// <summary>The kinds of stream the playlist's media carries, each once.</summary>
    private static async Task<IReadOnlyList<string>> StreamTypesAsync(string playlist)
    {
        var output = await RunAsync("ffprobe", $"-hide_banner -v error -show_entries stream=codec_type -of csv=p=0 \"{playlist}\"");
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().Order()];
    }

    /// <summary>A synthetic pair: a sine MP3 and a .cdg that opens on a Memory Preset and draws a tile.</summary>
    private async Task<string> CreateCdgPairAsync(string name, int seconds)
    {
        Directory.CreateDirectory(_workingDirectory);
        var mp3 = Path.Combine(_workingDirectory, name + ".mp3");
        await RunAsync("ffmpeg", $"-hide_banner -loglevel error -y -f lavfi -i sine=frequency=440 -t {seconds} -c:a libmp3lame \"{mp3}\"");
        Assert.True(File.Exists(mp3), "ffmpeg did not produce the sample");

        var packets = new byte[24 * 300 * seconds];
        (packets[0], packets[1], packets[4]) = (0x09, 1, 3);
        (packets[24], packets[25], packets[28], packets[29], packets[30], packets[31]) = (0x09, 6, 1, 2, 5, 10);
        var cdg = Path.ChangeExtension(mp3, ".cdg");
        await File.WriteAllBytesAsync(cdg, packets);

        return cdg;
    }

    private static async Task<string> RunAsync(string executable, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;

        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        await error;
        return output;
    }

    public void Dispose()
    {
        _service.Dispose();
        try { Directory.Delete(_workingDirectory, recursive: true); } catch { /* scratch */ }
    }

    private sealed class SoftwareOnly : IVideoEncoderSelector
    {
        public Task WarmAsync(VideoEncoderPreference preference) => Task.CompletedTask;

        public Task<VideoEncoderProfile> SelectAsync(VideoEncoderPreference preference, CancellationToken cancellationToken = default)
            => Task.FromResult(VideoEncoderProfile.Software);

        public void ReportFailure(VideoEncoderProfile encoder) { }
    }
}
