using System.Buffers.Binary;
using System.Globalization;

namespace KHost.LocalScreen.SystemAudio;

/// <summary>Turns what the device delivers into the page's chunks: stereo 16-bit samples at about
/// 22-24 kHz, <see cref="ChunkMilliseconds"/> at a time.</summary>
/// <remarks>Only a visualizer hears it, so the front left and right are enough and every few samples
/// are averaged into one. Not thread-safe: one capture feeds it at a time.</remarks>
internal sealed class SystemAudioChunker
{
    /// <summary>The visualizer's top band reaches 11025 Hz, so the rate never drops below twice that.</summary>
    internal const int LowestRate = 22050;

    /// <summary>Short enough that the picture keeps up with the beat; long enough to be a handful of messages a second.</summary>
    internal const int ChunkMilliseconds = 40;

    private SystemAudioFormat? _format;
    private int _factor = 1;
    private short[] _chunk = [];
    private int _filled;

    // A decimation group left part-way at the end of the last block.
    private float _sumLeft;
    private float _sumRight;
    private int _grouped;

    /// <summary>The rate chunks come out at for a device running at <paramref name="sampleRate"/>.</summary>
    internal static double OutputRate(int sampleRate) => (double)sampleRate / FactorFor(sampleRate);

    private static int FactorFor(int sampleRate) => Math.Max(1, sampleRate / LowestRate);

    /// <summary>Takes one block and hands each chunk it completes to <paramref name="chunkReady"/>.</summary>
    public void Add(ReadOnlySpan<byte> data, SystemAudioFormat format, Action<SystemAudioChunk> chunkReady)
    {
        if (_format != format) Begin(format);

        var frameBytes = format.BytesPerFrame;
        var sampleBytes = format.BytesPerSample;
        var frames = data.Length / frameBytes;

        for (var i = 0; i < frames; i++)
        {
            var frame = data.Slice(i * frameBytes, frameBytes);
            var left = Read(frame, format.Encoding);
            var right = format.Channels > 1 ? Read(frame[sampleBytes..], format.Encoding) : left;

            _sumLeft += left;
            _sumRight += right;
            if (++_grouped < _factor) continue;

            _chunk[_filled++] = ToShort(_sumLeft / _grouped);
            _chunk[_filled++] = ToShort(_sumRight / _grouped);
            (_sumLeft, _sumRight, _grouped) = (0, 0, 0);

            if (_filled < _chunk.Length) continue;

            chunkReady(new SystemAudioChunk(OutputRate(format.SampleRate), _chunk));
            _chunk = new short[_chunk.Length];
            _filled = 0;
        }
    }

    /// <summary>Drops whatever is part-way, for a capture starting afresh.</summary>
    public void Reset() => _format = null;

    private void Begin(SystemAudioFormat format)
    {
        _format = format;
        _factor = FactorFor(format.SampleRate);
        var framesPerChunk = Math.Max(1, (int)Math.Round(OutputRate(format.SampleRate) * ChunkMilliseconds / 1000));
        _chunk = new short[framesPerChunk * 2];
        _filled = 0;
        (_sumLeft, _sumRight, _grouped) = (0, 0, 0);
    }

    private static float Read(ReadOnlySpan<byte> sample, SystemAudioEncoding encoding) => encoding switch
    {
        SystemAudioEncoding.Float32 => BinaryPrimitives.ReadSingleLittleEndian(sample),
        SystemAudioEncoding.Pcm16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
        SystemAudioEncoding.Pcm24 => (sample[0] | (sample[1] << 8) | ((sbyte)sample[2] << 16)) / 8388608f,
        _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
    };

    private static short ToShort(float value)
        => float.IsNaN(value) ? (short)0 : (short)MathF.Round(Math.Clamp(value, -1f, 1f) * short.MaxValue);
}

/// <summary>One chunk for the page: interleaved left/right samples at <see cref="SampleRate"/>.</summary>
internal sealed record SystemAudioChunk(double SampleRate, short[] Samples)
{
    /// <summary>The page message: the samples as little-endian 16-bit, in base64 (the channel carries text).</summary>
    public string ToPageMessage()
    {
        var bytes = new byte[Samples.Length * 2];
        for (var i = 0; i < Samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), Samples[i]);

        return $"{{\"type\":\"system-audio-chunk\",\"rate\":{SampleRate.ToString(CultureInfo.InvariantCulture)},\"data\":\"{Convert.ToBase64String(bytes)}\"}}";
    }
}
