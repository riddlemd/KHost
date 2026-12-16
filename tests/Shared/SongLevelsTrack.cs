using System.Buffers.Binary;
using KHost.Domain.Services.Displays.LocalScreen;

namespace KHost.Tests.Shared;

/// <summary>Reads a <see cref="SongLevels"/> track back, as the screen does in JS: the tests' oracle
/// for what the host wrote. Linked into both test projects.</summary>
internal static class SongLevelsTrack
{
    /// <summary>The track's frames as [frame][channel][band] bytes; null for anything that is not one.</summary>
    public static byte[][][]? Decode(ReadOnlySpan<byte> track)
    {
        if (track.Length < SongLevels.HeaderLength || !track[..4].SequenceEqual(SongLevels.Magic)
            || track[4] != SongLevels.Version) return null;

        int bands = track[6], channels = track[7];
        var count = BinaryPrimitives.ReadUInt32LittleEndian(track[8..]);
        if (bands == 0 || channels == 0 || track.Length != SongLevels.HeaderLength + (long)count * bands * channels) return null;

        var frames = new byte[count][][];
        var at = SongLevels.HeaderLength;

        for (var frame = 0; frame < count; frame++)
        {
            frames[frame] = new byte[channels][];
            for (var channel = 0; channel < channels; channel++)
            {
                frames[frame][channel] = track.Slice(at, bands).ToArray();
                at += bands;
            }
        }

        return frames;
    }
}
