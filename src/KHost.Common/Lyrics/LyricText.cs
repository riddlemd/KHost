using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace KHost.Common.Lyrics;

/// <summary>Turns a lyrics file's bytes into text, whatever its writer saved it as.</summary>
public static class LyricText
{
    // Windows-1252 differs from Latin-1 only in 0x80-0x9F. The five bytes 1252 leaves undefined
    // (0x81, 0x8D, 0x8F, 0x90, 0x9D) keep their Latin-1 meaning, as Windows itself decodes them.
    private const string Cp1252High =
        "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F" +
        "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    /// <summary>UTF-8 or UTF-16 when a byte-order mark says so; else UTF-8 when the bytes are valid
    /// UTF-8; else Windows-1252, which is what older Western Windows tools ("ANSI") wrote.</summary>
    /// <remarks>
    /// <para>A file that is mostly UTF-8 with a few bytes that are not (a curly quote pasted from an
    /// older tool, a file cut mid-character) stays UTF-8, and each stray byte is read as Windows-1252.
    /// The whole file is read as Windows-1252 only when its bytes that are not UTF-8 outnumber the
    /// UTF-8 characters beyond ASCII.</para>
    /// <para>Other legacy encodings (Shift-JIS, GBK, EUC-KR, Cyrillic or Greek code pages) are not
    /// detected and come out wrong; a plugin for a format that declares its encoding decodes it itself.
    /// UTF-16 needs its byte-order mark.</para>
    /// <para>Never throws on content: every byte sequence decodes. The mark itself is not part of the
    /// text.</para>
    /// </remarks>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        if (Utf8.IsValid(bytes)) return Encoding.UTF8.GetString(bytes);

        // Read it as UTF-8 with each stray byte as 1252, counting both kinds as we go.
        var text = new StringBuilder(bytes.Length);
        int utf8Letters = 0, strayBytes = 0;
        for (var i = 0; i < bytes.Length;)
        {
            var b = bytes[i];
            if (b < 0x80) { text.Append((char)b); i++; }
            else if (Rune.DecodeFromUtf8(bytes.AsSpan(i), out var rune, out var used) == OperationStatus.Done)
            {
                text.Append(rune.ToString());
                utf8Letters++;
                i += used;
            }
            else
            {
                text.Append(Cp1252(b));
                strayBytes++;
                i++;
            }
        }

        // In a real 1252 file an accented letter is followed by ASCII, so its stray bytes far
        // outnumber the pairs that happen to be valid UTF-8.
        if (utf8Letters >= strayBytes) return text.ToString();

        var cp1252 = new StringBuilder(bytes.Length);
        foreach (var b in bytes) cp1252.Append(Cp1252(b));
        return cp1252.ToString();
    }

    private static char Cp1252(byte b) => b is >= 0x80 and <= 0x9F ? Cp1252High[b - 0x80] : (char)b;
}
