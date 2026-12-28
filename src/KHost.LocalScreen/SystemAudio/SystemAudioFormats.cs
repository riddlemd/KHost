using NAudio.Wave;

namespace KHost.LocalScreen.SystemAudio;

internal static class SystemAudioFormats
{
    /// <summary>A device's mix format as this screen reads it. Throws for one it cannot read.</summary>
    public static SystemAudioFormat From(WaveFormat format)
    {
        var encoding = format switch
        {
            { Encoding: WaveFormatEncoding.IeeeFloat, BitsPerSample: 32 } => SystemAudioEncoding.Float32,
            { Encoding: WaveFormatEncoding.Pcm } => PcmOf(format.BitsPerSample),
            WaveFormatExtensible { SubFormat: var sub } when sub == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT && format.BitsPerSample == 32
                => SystemAudioEncoding.Float32,
            WaveFormatExtensible { SubFormat: var sub } when sub == AudioMediaSubtypes.MEDIASUBTYPE_PCM => PcmOf(format.BitsPerSample),
            _ => (SystemAudioEncoding?)null,
        };

        if (encoding is null || format.Channels < 1 || format.SampleRate < 1)
            throw new NotSupportedException($"The output device's format ({format}) can't be read.");

        return new SystemAudioFormat(format.SampleRate, format.Channels, encoding.Value);

        SystemAudioEncoding? PcmOf(int bits) => bits switch
        {
            16 => SystemAudioEncoding.Pcm16,
            24 => SystemAudioEncoding.Pcm24,
            32 => SystemAudioEncoding.Pcm32,
            _ => null,
        };
    }
}
