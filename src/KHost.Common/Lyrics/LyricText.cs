using System.Text;

namespace KHost.Common.Lyrics;

/// <summary>Turns a lyrics file's bytes into text, whatever its writer saved it as.</summary>
public static class LyricText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Windows-1252 differs from Latin-1 only in 0x80-0x9F. The five bytes 1252 leaves undefined
    // (0x81, 0x8D, 0x8F, 0x90, 0x9D) keep their Latin-1 meaning, as Windows itself decodes them.
    private const string Cp1252High =
        "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F" +
        "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    /// <summary>UTF-8 or UTF-16 when a byte-order mark says so, else UTF-8 when the bytes are valid
    /// UTF-8, else Windows-1252, which is what older Western Windows tools ("ANSI") wrote.</summary>
    /// <remarks>Never throws on content: every byte sequence decodes as one of these. The mark itself
    /// is not part of the text.</remarks>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            var cp1252 = new StringBuilder(bytes.Length);
            foreach (var b in bytes) cp1252.Append(Cp1252(b));
            return cp1252.ToString();
        }
    }

    private static char Cp1252(byte b) => b is >= 0x80 and <= 0x9F ? Cp1252High[b - 0x80] : (char)b;
}
