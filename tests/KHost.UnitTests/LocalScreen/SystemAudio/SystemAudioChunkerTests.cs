using System.Buffers.Binary;
using System.Text.Json;
using KHost.LocalScreen.SystemAudio;

namespace KHost.UnitTests.LocalScreen.SystemAudio;

/// <summary>The device's samples become the page's chunks: stereo 16-bit at 22-24 kHz, 40 ms at a time.</summary>
public class SystemAudioChunkerTests
{
    private readonly SystemAudioChunker _chunker = new();
    private readonly List<SystemAudioChunk> _chunks = [];

    private void Add(byte[] data, SystemAudioFormat format) => _chunker.Add(data, format, _chunks.Add);

    private static byte[] Floats(params float[] samples)
    {
        var bytes = new byte[samples.Length * 4];
        for (var i = 0; i < samples.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), samples[i]);
        return bytes;
    }

    private static byte[] Repeat(byte[] frame, int times) => [.. Enumerable.Repeat(frame, times).SelectMany(f => f)];

    [Theory]
    [InlineData(48000, 24000)]
    [InlineData(44100, 22050)]
    [InlineData(96000, 24000)]
    [InlineData(32000, 32000)]
    public void OutputRate_NeverDropsBelowTwiceTheVisualizersTopBand(int deviceRate, double expected)
        => Assert.Equal(expected, SystemAudioChunker.OutputRate(deviceRate));

    [Fact]
    public void Add_FortyMillisecondsOfSound_MakesOneChunk()
    {
        var format = new SystemAudioFormat(48000, 2, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(0.25f, -0.25f), 1920), format);

        var chunk = Assert.Single(_chunks);
        Assert.Equal((24000d, 960 * 2), (chunk.SampleRate, chunk.Samples.Length));
    }

    [Fact]
    public void Add_LessThanAChunk_KeepsItForTheNextBlock()
    {
        var format = new SystemAudioFormat(48000, 2, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(0, 0), 1000), format);
        Add(Repeat(Floats(0, 0), 920), format);

        Assert.Single(_chunks);
    }

    [Fact]
    public void Add_AveragesEachPairOfSamples_AtFortyEightKilohertz()
    {
        var format = new SystemAudioFormat(48000, 2, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(1f, 0f, 0f, -1f), 960), format);

        Assert.Equal([16384, -16384], _chunks[0].Samples[..2].Select(s => (int)s));
    }

    [Fact]
    public void Add_SurroundSound_KeepsTheFrontLeftAndRight()
    {
        var format = new SystemAudioFormat(32000, 6, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(0.5f, -0.5f, 1f, 1f, 1f, 1f), 1280), format);

        Assert.Equal([16384, -16384], _chunks[0].Samples[..2].Select(s => (int)s));
    }

    [Fact]
    public void Add_Mono_GoesToBothSides()
    {
        var format = new SystemAudioFormat(32000, 1, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(0.5f), 1280), format);

        Assert.Equal([16384, 16384], _chunks[0].Samples[..2].Select(s => (int)s));
    }

    [Theory]
    [InlineData(16, new byte[] { 0x00, 0x40 })]
    [InlineData(24, new byte[] { 0x00, 0x00, 0x40 })]
    [InlineData(32, new byte[] { 0x00, 0x00, 0x00, 0x40 })]
    public void Add_IntegerSamples_ReadAsTheirShareOfFullScale(int bits, byte[] half)
    {
        var encoding = bits switch { 16 => SystemAudioEncoding.Pcm16, 24 => SystemAudioEncoding.Pcm24, _ => SystemAudioEncoding.Pcm32 };
        var format = new SystemAudioFormat(32000, 1, encoding);

        Add(Repeat(half, 1280), format);

        Assert.Equal(16384, _chunks[0].Samples[0]);
    }

    [Fact]
    public void Add_Negative24BitSamples_KeepTheirSign()
    {
        var format = new SystemAudioFormat(32000, 1, SystemAudioEncoding.Pcm24);

        Add(Repeat([0x00, 0x00, 0xC0], 1280), format);

        Assert.Equal(-16384, _chunks[0].Samples[0]);
    }

    [Fact]
    public void Add_PastFullScale_IsClipped()
    {
        var format = new SystemAudioFormat(32000, 2, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(4f, -4f), 1280), format);

        Assert.Equal([short.MaxValue, -short.MaxValue], _chunks[0].Samples[..2].Select(s => (int)s));
    }

    [Fact]
    public void Add_AnotherFormat_StartsAFreshChunk()
    {
        var first = new SystemAudioFormat(48000, 2, SystemAudioEncoding.Float32);
        var second = new SystemAudioFormat(44100, 2, SystemAudioEncoding.Float32);

        Add(Repeat(Floats(0, 0), 1000), first);
        Add(Repeat(Floats(0, 0), 1764), second);

        Assert.Equal([(22050d, 882 * 2)], _chunks.Select(c => (c.SampleRate, c.Samples.Length)));
    }

    [Fact]
    public void Reset_DropsWhatWasPartWay()
    {
        var format = new SystemAudioFormat(48000, 2, SystemAudioEncoding.Float32);
        Add(Repeat(Floats(0, 0), 1000), format);

        _chunker.Reset();
        Add(Repeat(Floats(0, 0), 920), format);

        Assert.Empty(_chunks);
    }

    [Fact]
    public void ToPageMessage_CarriesTheRateAndTheSamplesAsLittleEndianBase64()
    {
        var chunk = new SystemAudioChunk(22050, [1, -2]);

        using var message = JsonDocument.Parse(chunk.ToPageMessage());

        var root = message.RootElement;
        Assert.Equal("system-audio-chunk", root.GetProperty("type").GetString());
        Assert.Equal(22050, root.GetProperty("rate").GetDouble());
        Assert.Equal(new byte[] { 0x01, 0x00, 0xFE, 0xFF }, Convert.FromBase64String(root.GetProperty("data").GetString()!));
    }
}
