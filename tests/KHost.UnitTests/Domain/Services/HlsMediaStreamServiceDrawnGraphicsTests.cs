using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Playback;
using KHost.Domain.Services.VideoEncoding;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>A CD+G opened for a display that draws its graphics itself: the encode is the companion
/// audio alone, and the disc's bytes go into the session to be served with it.</summary>
/// <remarks>ffmpeg is found nowhere, so a run stops right after its command line is logged; the
/// serving itself, with ffmpeg, is in the integration tests.</remarks>
public sealed class HlsMediaStreamServiceDrawnGraphicsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-drawn-graphics-");
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private readonly ISongVolumes _songVolumes = Substitute.For<ISongVolumes>();
    private readonly CommandLineLogger _logger = new();
    private readonly HlsMediaStreamService _service;

    public HlsMediaStreamServiceDrawnGraphicsTests()
    {
        _ffmpeg.Locate(FFmpegTool.FFmpeg).Returns((string?)null);
        _songVolumes.For(Arg.Any<string>()).Returns(SongVolumeLevels.Default);

        _service = new HlsMediaStreamService(
            _logger,
            new TestOptionsMonitor<HlsMediaStreamService.ServiceOptions>(new HlsMediaStreamService.ServiceOptions
            {
                WorkingDirectory = Streams,
                BaseAddress = "http://127.0.0.1:5251",
            }),
            new PlayableMediaSourceService(NullLogger<PlayableMediaSourceService>.Instance, [new ZippedKaraokeSource()]),
            TimeProvider.System,
            _ffmpeg,
            Substitute.For<IVideoEncoderSelector>(),
            songVolumes: _songVolumes);
    }

    private string Streams => Path.Combine(_root.FullName, "streams");

    public void Dispose()
    {
        _service.Dispose();

        try { _root.Delete(recursive: true); } catch (IOException) { }
    }

    private string Song(string name, byte[]? bytes = null)
    {
        var path = Path.Combine(_root.FullName, name);
        File.WriteAllBytes(path, bytes ?? [1, 2, 3]);
        return path;
    }

    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_EncodesTheCompanionAudioAlone()
    {
        var cdg = Song("a.cdg");
        var mp3 = Song("a.mp3");

        await Assert.ThrowsAsync<KHostException>(() => _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.Zero, 0, 0, null));

        var line = Assert.Single(_logger.CommandLines);
        Assert.Contains($"-i \"{mp3}\"", line);
        Assert.DoesNotContain(".cdg", line);
        Assert.DoesNotContain("-c:v", line);
        Assert.DoesNotContain("-filter_complex", line);
        // Audio only, and never the MP3's cover as a one-frame picture.
        Assert.Contains("-map 0:a:0?", line);
        Assert.DoesNotContain("0:V", line);
    }

    /// <summary>The audio seeks on its input, where a .cdg had to seek on its output and eat frames.</summary>
    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_CarriesTheKeyTempoAndPlace()
    {
        var cdg = Song("a.cdg");
        Song("a.mp3");

        await Assert.ThrowsAsync<KHostException>(() => _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.FromSeconds(42), 2, -10, null));

        var line = Assert.Single(_logger.CommandLines);
        Assert.StartsWith("ffmpeg -hide_banner -nostdin -loglevel error -ss 42.000 -i ", line);
        Assert.Contains("asetrate=44100*", line);
        Assert.Contains("atempo=", line);
    }

    /// <summary>The song volume belongs to the file playback loaded, the .cdg, not the audio beside it.</summary>
    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_PlaysAtTheLoadedSongsVolume()
    {
        var cdg = Song("a.cdg");
        Song("a.mp3");
        _songVolumes.For(cdg).Returns(150);

        await Assert.ThrowsAsync<KHostException>(() => _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.Zero, 0, 0, null));

        Assert.Contains("volume=1.500", Assert.Single(_logger.CommandLines));
    }

    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_AZippedPair_PlaysTheAudioItUnpacksIntoTheSession()
    {
        var zip = KaraokeZipFixture.Write(_root.FullName, "a.zip",
            ("a.cdg", KaraokeZipFixture.Graphics), ("a.mp3", KaraokeZipFixture.Audio));

        await Assert.ThrowsAsync<KHostException>(() => _service.OpenUnderDrawnGraphicsAsync(zip, TimeSpan.Zero, 0, 0, null));

        var line = Assert.Single(_logger.CommandLines);
        Assert.Contains($"{Path.DirectorySeparatorChar}karaoke.mp3\"", line);
        Assert.StartsWith(Streams, line[(line.IndexOf("-i \"", StringComparison.Ordinal) + 4)..]);
    }

    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_SomethingThatIsNotCdg_IsRefusedAndLeavesNoSession()
    {
        var mp3 = Song("a.mp3");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.OpenUnderDrawnGraphicsAsync(mp3, TimeSpan.Zero, 0, 0, null));

        Assert.Empty(_logger.CommandLines);
        Assert.Empty(Directory.EnumerateDirectories(Streams));
    }

    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_ACdgWithNoAudio_IsRefusedAndLeavesNoSession()
    {
        var cdg = Song("lonely.cdg");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.Zero, 0, 0, null));

        Assert.Empty(Directory.EnumerateDirectories(Streams));
    }

    /// <summary>A failed open sweeps the copy it made: nothing else holds the session to close it by.</summary>
    [Fact]
    public async Task OpenUnderDrawnGraphicsAsync_AnEncodeThatCannotStart_LeavesNoCopyBehind()
    {
        var cdg = Song("a.cdg");
        Song("a.mp3");

        await Assert.ThrowsAsync<KHostException>(() => _service.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.Zero, 0, 0, null));

        Assert.Empty(Directory.EnumerateDirectories(Streams));
    }

    [Fact]
    public void GraphicsFor_AnAddressNoSessionDrawsOver_IsNull()
    {
        Assert.Null(_service.GraphicsFor("http://127.0.0.1:5251/media/nosuchsession/stream.m3u8"));
        Assert.Null(_service.GraphicsFor("http://elsewhere/media/x/stream.m3u8"));
        Assert.Null(_service.GraphicsFor("not even an address"));
    }

    [Fact]
    public void PlaceInSession_CopiesALooseDiscUnderTheServedName()
    {
        var cdg = Song("Some Song.cdg", [9, 8, 7]);
        var session = Directory.CreateDirectory(Path.Combine(_root.FullName, "session")).FullName;

        var name = DrawnGraphics.PlaceInSession(cdg, session);

        Assert.Equal("karaoke.cdg", name);
        Assert.Equal([9, 8, 7], File.ReadAllBytes(Path.Combine(session, name)));
        Assert.True(File.Exists(cdg), "the library's file is left where it was");
    }

    /// <summary>A zipped pair's graphics were unpacked there already, under that very name.</summary>
    [Fact]
    public void PlaceInSession_ADiscAlreadyInTheSession_IsLeftAsItIs()
    {
        var session = Directory.CreateDirectory(Path.Combine(_root.FullName, "session")).FullName;
        var unpacked = Path.Combine(session, "karaoke.cdg");
        File.WriteAllBytes(unpacked, [4, 5]);

        Assert.Equal("karaoke.cdg", DrawnGraphics.PlaceInSession(unpacked, session));
        Assert.Equal([4, 5], File.ReadAllBytes(unpacked));
    }

    private sealed class CommandLineLogger : ILogger<HlsMediaStreamService>
    {
        private readonly List<string> _commandLines = [];

        public IReadOnlyList<string> CommandLines { get { lock (_commandLines) return [.. _commandLines]; } }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> fields
                && fields.Any(field => field is { Key: "{OriginalFormat}", Value: "ffmpeg {Arguments}" }))
            {
                lock (_commandLines) _commandLines.Add(formatter(state, exception));
            }
        }
    }
}
