using System.Text;

namespace KHost.Common.Lyrics;

/// <summary>Turns a lyrics file's bytes into text, whatever its writer saved it as.</summary>
public static class LyricText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>UTF-8 or UTF-16 when a byte-order mark says so, else UTF-8 when the bytes are valid
    /// UTF-8, else Latin-1, which is what older Western tools wrote.</summary>
    /// <remarks>Never throws on content: every byte sequence decodes as one of these. The mark itself
    /// is not part of the text.</remarks>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }
}
