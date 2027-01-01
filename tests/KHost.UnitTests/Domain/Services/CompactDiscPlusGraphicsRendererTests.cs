using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;

namespace KHost.UnitTests.Domain.Services;

public class CompactDiscPlusGraphicsRendererTests
{
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private readonly ICdgBackgroundChoice _background = Substitute.For<ICdgBackgroundChoice>();
    private readonly IDrawnGraphicsStreamService _drawn = Substitute.For<IDrawnGraphicsStreamService>();

    private CompactDiscPlusGraphicsRenderer Renderer() => new(_streams, _background, _drawn);

    private static MediaStreamSession Session(string source, string id = "session-1", int pitch = 0, int tempo = 0, TimeSpan offset = default) => new()
    {
        Id = id,
        SourcePath = source,
        PlaylistUrl = $"http://host/media/{id}/stream.m3u8",
        StartOffset = offset,
        Pitch = pitch,
        Tempo = tempo,
    };

    /// <summary>A loose pair in a folder of its own, deleted afterwards.</summary>
    private static async Task WithPairAsync(Func<string, Task> test)
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;
        try
        {
            var cdg = Path.Combine(directory, "a.cdg");
            await File.WriteAllBytesAsync(cdg, [1]);
            await File.WriteAllBytesAsync(Path.Combine(directory, "a.mp3"), [1]);
            await test(cdg);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>The local screen at a venue showing its own background: the audio alone, the screen
    /// drawing the disc, with the song's key, tempo, mix and place passed on as for any encode.</summary>
    [Fact]
    public async Task RenderAsync_TheVenuesBackgroundOnADisplayThatDrawsTheDisc_OpensTheAudioForItToDrawOver()
        => await WithPairAsync(async cdg =>
        {
            _background.ShowsVenueAsync(Arg.Any<CancellationToken>()).Returns(true);
            var mix = new AudioMix([], LeadVolume: 30, BackingVolume: 80);
            _drawn.OpenUnderDrawnGraphicsAsync(cdg, TimeSpan.FromSeconds(42), 2, -10, mix, Arg.Any<CancellationToken>())
                .Returns(Session(cdg, "drawn", 2, -10, TimeSpan.FromSeconds(42)));

            var rendition = await Renderer().RenderAsync(new MediaRenderRequest
            {
                FilePath = cdg, Target = RenderTarget.None, StartOffset = TimeSpan.FromSeconds(42), Pitch = 2, Tempo = -10, Mix = mix,
            });

            Assert.Equal("http://host/media/drawn/stream.m3u8", rendition?.Url);
            Assert.Equal((TimeSpan.FromSeconds(42), 2, -10, false), (rendition!.StartOffset, rendition.Pitch, rendition.Tempo, rendition.SeekableInPlace));
            Assert.Equal("drawn", rendition.Session?.Id);
            await _streams.DidNotReceiveWithAnyArgs().OpenAsync(default!);
        });

    /// <summary>The disc's own background is today's encode, asked exactly as before.</summary>
    [Fact]
    public async Task RenderAsync_TheDiscsOwnBackground_EncodesAsItAlwaysHas()
        => await WithPairAsync(async cdg =>
        {
            _background.ShowsVenueAsync(Arg.Any<CancellationToken>()).Returns(false);
            _streams.OpenAsync(cdg, TimeSpan.FromSeconds(5), 1, 20, null, Arg.Any<CancellationToken>()).Returns(Session(cdg));

            var rendition = await Renderer().RenderAsync(new MediaRenderRequest
            {
                FilePath = cdg, Target = RenderTarget.None, StartOffset = TimeSpan.FromSeconds(5), Pitch = 1, Tempo = 20,
            });

            Assert.Equal("http://host/media/session-1/stream.m3u8", rendition?.Url);
            await _drawn.DidNotReceiveWithAnyArgs().OpenUnderDrawnGraphicsAsync(default!, default, default, default, default);
        });

    /// <summary>Without the choice wired (a host or test built without it) every CD+G keeps the encode.</summary>
    [Fact]
    public async Task RenderAsync_WithNothingToAsk_EncodesAsItAlwaysHas()
        => await WithPairAsync(async cdg =>
        {
            _streams.OpenAsync(cdg, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>()).Returns(Session(cdg));

            var rendition = await new CompactDiscPlusGraphicsRenderer(_streams, background: null, drawnGraphics: _drawn).RenderAsync(Request(cdg));

            Assert.Equal("http://host/media/session-1/stream.m3u8", rendition?.Url);
            await _drawn.DidNotReceiveWithAnyArgs().OpenUnderDrawnGraphicsAsync(default!, default, default, default, default);
        });

    /// <summary>A zipped pair is judged, then opened whole for the screen to draw: the stream service
    /// unpacks it into the session, graphics and all.</summary>
    [Fact]
    public async Task RenderAsync_AZippedPairOnTheVenuesBackground_IsOpenedForTheScreenToDraw()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var zip = KaraokeZipFixture.Write(directory, "a.zip",
                ("a.cdg", KaraokeZipFixture.Graphics), ("a.mp3", KaraokeZipFixture.Audio));
            _background.ShowsVenueAsync(Arg.Any<CancellationToken>()).Returns(true);
            _drawn.OpenUnderDrawnGraphicsAsync(zip, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
                .Returns(Session(zip, "drawn"));

            var rendition = await Renderer().RenderAsync(Request(zip));

            Assert.Equal("http://host/media/drawn/stream.m3u8", rendition?.Url);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Half a song is refused before anything is asked or opened, whatever the venue shows.</summary>
    [Fact]
    public async Task RenderAsync_NoAudioBesideIt_IsRefusedBeforeTheVenueIsAsked()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var cdg = Path.Combine(directory, "a.cdg");
            await File.WriteAllBytesAsync(cdg, [1]);
            _background.ShowsVenueAsync(Arg.Any<CancellationToken>()).Returns(true);

            var thrown = await Assert.ThrowsAsync<KHostException>(() => Renderer().RenderAsync(Request(cdg)));

            Assert.Equal("KH-CDG-NO-AUDIO", thrown.ReferenceCode);
            await _background.DidNotReceiveWithAnyArgs().ShowsVenueAsync(default);
            await _drawn.DidNotReceiveWithAnyArgs().OpenUnderDrawnGraphicsAsync(default!, default, default, default, default);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task RenderAsync_AZipThatIsNotOneSong_IsRefusedBeforeTheVenueIsAsked()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var zip = KaraokeZipFixture.Write(directory, "a.zip", ("a.cdg", KaraokeZipFixture.Graphics));
            _background.ShowsVenueAsync(Arg.Any<CancellationToken>()).Returns(true);

            await Assert.ThrowsAsync<KHostException>(() => Renderer().RenderAsync(Request(zip)));

            await _background.DidNotReceiveWithAnyArgs().ShowsVenueAsync(default);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("/songs/a.cdg", true)]
    [InlineData("/songs/A.CDG", true)]
    [InlineData("/songs/a.zip", true)]
    [InlineData("/songs/A.ZIP", true)]
    [InlineData("/songs/a.mp3", false)]
    [InlineData("/songs/a.mp4", false)]
    public void CanRender_ClaimsCompactDiscGraphicsLooseOrZippedAndNothingElse(string path, bool expected)
        => Assert.Equal(expected, new CompactDiscPlusGraphicsRenderer(_streams).CanRender(path));

    [Fact]
    public async Task RenderAsync_RefusesACdgWithNoAudioBesideIt()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var cdg = Path.Combine(directory, "a.cdg");
            await File.WriteAllBytesAsync(cdg, [1]);

            // Half a song. It used to encode and reach the room as silence, which is the one
            // symptom that never points at its own cause.
            var thrown = await Assert.ThrowsAsync<KHostException>(
                () => new CompactDiscPlusGraphicsRenderer(_streams).RenderAsync(Request(cdg)));

            Assert.Equal("KH-CDG-NO-AUDIO", thrown.ReferenceCode);

            // And nothing was started for it: refusing must not leave an ffmpeg behind.
            await _streams.DidNotReceiveWithAnyArgs().OpenAsync(default!);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task RenderAsync_RendersThroughTheStream_WhenTheAudioIsBesideIt()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var cdg = Path.Combine(directory, "a.cdg");
            await File.WriteAllBytesAsync(cdg, [1]);
            await File.WriteAllBytesAsync(Path.Combine(directory, "a.mp3"), [1]);

            _streams.OpenAsync(cdg, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
                .Returns(new MediaStreamSession
                {
                    Id = "session-1",
                    SourcePath = cdg,
                    PlaylistUrl = "http://host/media/session-1/stream.m3u8",
                    StartOffset = TimeSpan.Zero,
                    Pitch = 0,
                    Tempo = 0,
                });

            var rendition = await new CompactDiscPlusGraphicsRenderer(_streams).RenderAsync(Request(cdg));

            // Subcode graphics still have to be decoded into a picture, so the encode is inherited
            // rather than replaced — until the day a screen draws them itself.
            Assert.NotNull(rendition);
            Assert.Equal("http://host/media/session-1/stream.m3u8", rendition.Url);
            Assert.False(rendition.SeekableInPlace);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>A zip that is not one song fails with its own reason before any encode opens.</summary>
    [Fact]
    public async Task RenderAsync_RefusesAZipThatIsNotOneSong()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var zip = KaraokeZipFixture.Write(directory, "a.zip", ("a.cdg", KaraokeZipFixture.Graphics));

            var thrown = await Assert.ThrowsAsync<KHostException>(
                () => new CompactDiscPlusGraphicsRenderer(_streams).RenderAsync(Request(zip)));

            Assert.Equal(KaraokeZip.ShapeCode, thrown.ReferenceCode);
            await _streams.DidNotReceiveWithAnyArgs().OpenAsync(default!);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>The zip itself goes to the encode; the playable source writes the pair out there.</summary>
    [Fact]
    public async Task RenderAsync_RendersAZippedPairThroughTheStream()
    {
        var directory = Directory.CreateTempSubdirectory("khost-cdg").FullName;

        try
        {
            var zip = KaraokeZipFixture.Write(directory, "a.zip",
                ("a.cdg", KaraokeZipFixture.Graphics), ("a.mp3", KaraokeZipFixture.Audio));

            _streams.OpenAsync(zip, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
                .Returns(new MediaStreamSession
                {
                    Id = "session-1",
                    SourcePath = zip,
                    PlaylistUrl = "http://host/media/session-1/stream.m3u8",
                    StartOffset = TimeSpan.Zero,
                    Pitch = 0,
                    Tempo = 0,
                });

            var rendition = await new CompactDiscPlusGraphicsRenderer(_streams).RenderAsync(Request(zip));

            Assert.Equal("http://host/media/session-1/stream.m3u8", rendition?.Url);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static MediaRenderRequest Request(string filePath) => new()
    {
        FilePath = filePath,
        Target = RenderTarget.None,
    };
}
