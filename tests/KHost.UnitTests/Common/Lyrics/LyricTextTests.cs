using System.Text;
using KHost.Common.Lyrics;

namespace KHost.UnitTests.Common.Lyrics;

public class LyricTextTests
{
    private const string Text = "[00:01.00]Café";

    [Fact]
    public void Utf8_WithoutAMark_IsRead()
        => Assert.Equal(Text, LyricText.Decode(Encoding.UTF8.GetBytes(Text)));

    [Fact]
    public void Utf8_WithAMark_IsRead_AndTheMarkDropped()
        => Assert.Equal(Text, LyricText.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Text)]));

    [Fact]
    public void Utf16LittleEndian_WithAMark_IsRead()
        => Assert.Equal(Text, LyricText.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Text)]));

    [Fact]
    public void Utf16BigEndian_WithAMark_IsRead()
        => Assert.Equal(Text, LyricText.Decode([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Text)]));

    // An older Western tool's é is one byte, 0xE9, which is not valid UTF-8 on its own.
    [Fact]
    public void BytesThatAreNotUtf8_AreReadAsWindows1252()
        => Assert.Equal(Text, LyricText.Decode(Encoding.Latin1.GetBytes(Text)));

    [Fact]
    public void Windows1252_CurlyQuotesDashesEuroAndAccents_AreRead()
    {
        // "Don’t “stop” – €5 café … ™" as written by Notepad "ANSI" on a Western PC.
        byte[] cp1252 = [0x44, 0x6F, 0x6E, 0x92, 0x74, 0x20, 0x93, 0x73, 0x74, 0x6F, 0x70, 0x94, 0x20, 0x96, 0x20, 0x80, 0x35,
                         0x20, 0x63, 0x61, 0x66, 0xE9, 0x20, 0x85, 0x20, 0x99];

        Assert.Equal("Don\u2019t \u201Cstop\u201D \u2013 \u20AC5 café \u2026 \u2122", LyricText.Decode(cp1252));
    }

    // A real Latin-1 file has nothing in 0x80-0x9F, so reading it as 1252 loses nothing.
    [Fact]
    public void Latin1File_IsRead()
    {
        const string text = "[00:01.00]Ça déjà vu, señor, Größe ½ ©";

        Assert.Equal(text, LyricText.Decode(Encoding.Latin1.GetBytes(text)));
    }

    [Fact]
    public void EveryHighByte_IsReadAsTheFrameworksOwnWindows1252()
    {
        // The framework's code page, used here without registering it for the whole process.
        var framework = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

        for (var b = 0x80; b <= 0xFF; b++)
            Assert.Equal(framework.GetString([(byte)b]), LyricText.Decode([(byte)b, 0x20])[..1]);
    }

    [Fact]
    public void NoBytes_IsNoText()
        => Assert.Equal("", LyricText.Decode([]));
}
