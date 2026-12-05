using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.MixerHelp;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.MixerHelp;

/// <summary>What the reader asks a plugin for before measuring a song in the plugin's own container.</summary>
public class FfmpegSongToneReaderTests
{
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private readonly IMediaRendererService _renderers = Substitute.For<IMediaRendererService>();
    private readonly IStemStreamService _stems = Substitute.For<IStemStreamService>();
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private readonly ITimedLyricsService _lyrics = Substitute.For<ITimedLyricsService>();

    private static readonly Media Kit = new() { Title = "Don't Rush Me", FilePath = "/karaoke/karafun/community-4404.kit" };

    public FfmpegSongToneReaderTests()
    {
        _ffmpeg.Locate(FFmpegTool.FFmpeg).Returns("/usr/bin/ffmpeg");
        _renderers.RenderAsync(Arg.Any<MediaRenderRequest>(), Arg.Any<CancellationToken>())
            .Returns(new MediaRendition { Stems = [] });
    }

    private FfmpegSongToneReader Reader() => new(
        NullLogger<FfmpegSongToneReader>.Instance, _ffmpeg, _renderers, _stems, _streams, _lyrics);

    /// <summary>A CD+G rip (a KaraFun community upload) has no timed words and no stems: it would
    /// only start a second encode of the song to find nothing to measure.</summary>
    [Fact]
    public async Task AContainerWithNoTimedWords_IsSkipped_WithoutRenderingIt()
    {
        _lyrics.GetTimedLyricsAsync(Kit.FilePath, Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);

        Assert.Null(await Reader().MeasureAsync(Kit));

        await _renderers.DidNotReceiveWithAnyArgs().RenderAsync(default!, default);
    }

    [Fact]
    public async Task AContainerWithTimedWords_IsAskedForItsStems()
    {
        _lyrics.GetTimedLyricsAsync(Kit.FilePath, Arg.Any<CancellationToken>()).Returns(new TimedLyrics { DurationSeconds = 245, Bounds = new LyricBox(0, 0, 640, 360) });

        await Reader().MeasureAsync(Kit);

        await _renderers.Received(1).RenderAsync(
            Arg.Is<MediaRenderRequest>(r => r.FilePath == Kit.FilePath && r.Target.MixesStems), Arg.Any<CancellationToken>());
    }
}
