using KHost.Abstractions.Models;
using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The song volume in the host's own encode: after the voices are mixed and the key and
/// tempo moved, through a limiter only while boosted.</summary>
public class HlsSongVolumeArgumentsTests
{
    private static readonly IReadOnlyList<StemInput> Stems =
    [
        new StemInput("/s/m.ogg", AudioTrackRole.Music, 100),
        new StemInput("/s/l.ogg", AudioTrackRole.Lead, 40),
    ];

    [Fact]
    public void BuildAudioFilter_AtTheFilesOwnLevel_AddsNothing()
        => Assert.Equal("", HlsArguments.BuildAudioFilter(0, 0, 100));

    [Fact]
    public void BuildAudioFilter_TurnedDown_IsAVolumeAlone()
        => Assert.Equal("volume=0.500", HlsArguments.BuildAudioFilter(0, 0, 50));

    /// <summary>A boost is held under full scale rather than clipped; the limiter's own levelling is
    /// off, or every boosted song would be pushed to the ceiling.</summary>
    [Fact]
    public void BuildAudioFilter_Boosted_GoesThroughALimiter()
        => Assert.Equal("volume=1.400,alimiter=limit=0.977:level=disabled", HlsArguments.BuildAudioFilter(0, 0, 140));

    [Fact]
    public void BuildAudioFilter_WithAKeyChange_ComesAfterIt()
    {
        var filter = HlsArguments.BuildAudioFilter(2, 0, 150);

        Assert.StartsWith("aresample=44100,asetrate=", filter);
        Assert.EndsWith(",volume=1.500,alimiter=limit=0.977:level=disabled", filter);
    }

    [Theory]
    [InlineData(400, "volume=2.000,alimiter")]
    [InlineData(-20, "volume=0.000")]
    public void BuildAudioFilter_IsHeldToItsRange(int asked, string starts)
        => Assert.StartsWith(starts, HlsArguments.BuildAudioFilter(0, 0, asked));

    [Fact]
    public void BuildArguments_AnOrdinarySong_CarriesTheSongVolume()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { SongVolume = 60 });

        Assert.Contains("-af \"volume=0.600\"", arguments);
    }

    [Fact]
    public void BuildArguments_AMixedSong_TurnsTheWholeMix()
    {
        var mix = new AudioMix(
            [new AudioTrack(0, AudioTrackRole.Music, "M"), new AudioTrack(1, AudioTrackRole.Lead, "L")], 40, 100);

        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = mix, SongVolume = 130 });

        Assert.Contains("[x]volume=1.300,alimiter=limit=0.977:level=disabled[a]", arguments);
    }

    [Fact]
    public void BuildStemArguments_TurnsTheWholeMix()
    {
        var arguments = HlsArguments.BuildStemArguments(Stems, TimeSpan.Zero, 0, 0, 2, songVolume: 80);

        Assert.Contains("[x]volume=0.800[a]", arguments);
    }

    [Fact]
    public void BuildStemArguments_AtTheFilesOwnLevel_IsAsBefore()
        => Assert.Contains("[x]anull[a]", HlsArguments.BuildStemArguments(Stems, TimeSpan.Zero, 0, 0, 2));
}
