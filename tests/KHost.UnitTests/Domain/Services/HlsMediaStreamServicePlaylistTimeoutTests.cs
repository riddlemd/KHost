using System.Runtime.InteropServices;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.VideoEncoding;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>An encoder that runs and lists nothing is stuck, which is the machine's trouble and not the
/// file's; one that exits without a playlist is a bad file. Callers tell them apart by the type.</summary>
/// <remarks>A stand-in script plays ffmpeg. The clock steps at each look, so the 15 s wait ends in real time
/// only as fast as the looks come (one per 25 ms).</remarks>
public sealed class HlsMediaStreamServicePlaylistTimeoutTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-playlist-timeout-");
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private HlsMediaStreamService? _service;

    /// <param name="step">How far the clock moves at each look: big ends the wait at once, small leaves a
    /// script that exits the real time it needs to be seen gone, even on a loaded machine.</param>
    private HlsMediaStreamService Service(TimeSpan step) => _service = new HlsMediaStreamService(
            NullLogger<HlsMediaStreamService>.Instance,
            new TestOptionsMonitor<HlsMediaStreamService.ServiceOptions>(new HlsMediaStreamService.ServiceOptions
            {
                WorkingDirectory = Path.Combine(_root.FullName, "streams"),
            }),
            new PlayableMediaSourceService(NullLogger<PlayableMediaSourceService>.Instance, []),
            new FakeTimeProvider { AutoAdvanceAmount = step },
            _ffmpeg,
            new SoftwareEncoderSelector());

    public void Dispose()
    {
        _service?.Dispose();

        try { _root.Delete(recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task OpenUnderDrawnWordsAsync_FfmpegRunsAndListsNothing_TimesOut()
    {
        _ffmpeg.Locate(FFmpegTool.FFmpeg).Returns(Script("stay"));

        await Assert.ThrowsAsync<TimeoutException>(
            () => Service(TimeSpan.FromSeconds(1)).OpenUnderDrawnWordsAsync(Song(), TimeSpan.Zero, 0, 0, null));
    }

    [Fact]
    public async Task OpenUnderDrawnWordsAsync_FfmpegExitsListingNothing_IsNotATimeout()
    {
        _ffmpeg.Locate(FFmpegTool.FFmpeg).Returns(Script("leave"));

        // 12.5 ms of clock per 25 ms look: the 15 s wait lasts about 30 s of real time, far more than an
        // exiting script needs to be seen gone on a loaded machine, and the test still ends as soon as it is.
        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => Service(TimeSpan.FromMilliseconds(12.5)).OpenUnderDrawnWordsAsync(Song(), TimeSpan.Zero, 0, 0, null));

        Assert.IsType<InvalidOperationException>(error);
    }

    private string Song()
    {
        var path = Path.Combine(_root.FullName, "song.mp3");
        File.WriteAllText(path, "not really media");
        return path;
    }

    /// <summary>"stay" lives until killed, writing nothing; "leave" ends at once.</summary>
    private string Script(string behavior)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var cmd = Path.Combine(_root.FullName, behavior + ".cmd");
            File.WriteAllText(cmd, behavior == "stay" ? "@ping -n 60 127.0.0.1 >nul\r\n" : "@exit /b 1\r\n");
            return cmd;
        }

        var sh = Path.Combine(_root.FullName, behavior + ".sh");
        File.WriteAllText(sh, behavior == "stay" ? "#!/bin/sh\nexec sleep 60\n" : "#!/bin/sh\nexit 1\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }
}
