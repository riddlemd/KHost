using KHost.LocalScreen.SystemAudio;
using NAudio.Wave;

namespace KHost.UnitTests.LocalScreen.SystemAudio;

/// <summary>Which output device formats the screen can read: the shared-mode mix formats Windows uses.</summary>
public class SystemAudioFormatsTests
{
    [Fact]
    public void From_TheUsualMixFormat_IsFloatStereo()
        => Assert.Equal(
            new SystemAudioFormat(48000, 2, SystemAudioEncoding.Float32),
            SystemAudioFormats.From(new WaveFormatExtensible(48000, 32, 2, useIeeeFloat: true, validBitsPerSample: 32, channelMask: 3)));

    [Fact]
    public void From_PlainFloat_IsFloat()
        => Assert.Equal(SystemAudioEncoding.Float32, SystemAudioFormats.From(WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)).Encoding);

    [Theory]
    [InlineData(16, 2)]
    [InlineData(24, 3)]
    [InlineData(32, 4)]
    public void From_ExtensiblePcm_ReadsItsDepth(int bits, int bytesPerSample)
    {
        var format = SystemAudioFormats.From(new WaveFormatExtensible(48000, bits, 2, useIeeeFloat: false, validBitsPerSample: bits, channelMask: 3));

        Assert.Equal((false, bytesPerSample), (format.Encoding == SystemAudioEncoding.Float32, format.BytesPerSample));
    }

    [Fact]
    public void From_PlainPcm_ReadsItsDepth()
        => Assert.Equal(SystemAudioEncoding.Pcm16, SystemAudioFormats.From(new WaveFormat(44100, 16, 2)).Encoding);

    [Fact]
    public void From_SurroundSound_KeepsItsChannels()
        => Assert.Equal(6, SystemAudioFormats.From(new WaveFormatExtensible(48000, 32, 6, useIeeeFloat: true, validBitsPerSample: 32, channelMask: 0x3F)).Channels);

    /// <summary>A frame of no samples would never move the chunker along.</summary>
    [Fact]
    public void From_NoChannels_Throws()
        => Assert.Throws<NotSupportedException>(() => SystemAudioFormats.From(
            WaveFormat.CreateCustomFormat(WaveFormatEncoding.IeeeFloat, 48000, 0, 0, 0, 32)));

    [Fact]
    public void From_NoSampleRate_Throws()
        => Assert.Throws<NotSupportedException>(() => SystemAudioFormats.From(
            WaveFormat.CreateCustomFormat(WaveFormatEncoding.IeeeFloat, 0, 2, 0, 8, 32)));

    [Fact]
    public void From_AFormatItCannotRead_Throws()
        => Assert.Throws<NotSupportedException>(() => SystemAudioFormats.From(new WaveFormat(44100, 8, 2)));
}
