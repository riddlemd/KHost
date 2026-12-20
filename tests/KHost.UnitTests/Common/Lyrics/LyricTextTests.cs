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

    [Fact]
    public void AMarkAlone_IsNoText()
        => Assert.Equal("", LyricText.Decode([0xEF, 0xBB, 0xBF]));

    // As documented: UTF-16 needs its mark. Without one its bytes are valid UTF-8, NULs and all.
    [Fact]
    public void Utf16_WithoutAMark_IsNotDetected()
        => Assert.Equal("[\0H\0i\0]\0", LyricText.Decode(Encoding.Unicode.GetBytes("[Hi]")));

    [Fact]
    public void Ascii_IsRead()
        => Assert.Equal("[00:01.00]Hello", LyricText.Decode(Encoding.ASCII.GetBytes("[00:01.00]Hello")));

    [Fact]
    public void Utf8WithAccents_IsRead()
        => Assert.Equal("[00:01.00]Café Niño über", LyricText.Decode(Encoding.UTF8.GetBytes("[00:01.00]Café Niño über")));

    [Fact]
    public void Utf8Cjk_IsRead()
        => Assert.Equal("[00:01.00]君の名前を呼んでいる 사랑해 שלום",
            LyricText.Decode(Encoding.UTF8.GetBytes("[00:01.00]君の名前を呼んでいる 사랑해 שלום")));

    [Fact]
    public void Utf8WithOneStrayByte_StaysUtf8()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("[00:01.00]Café 日本語\n[00:05.00]Niño"), 0x0A, 0xFF];

        Assert.Equal("[00:01.00]Café 日本語\n[00:05.00]Niño\nÿ", LyricText.Decode(bytes));
    }

    [Fact]
    public void Utf8WithA1252ApostrophePasted_ReadsBoth()
    {
        // "Café" in UTF-8, then "Don’t" with a 1252 apostrophe (0x92) pasted in.
        byte[] bytes = [.. Encoding.UTF8.GetBytes("Café Don"), 0x92, .. "t"u8];

        Assert.Equal("Café Don\u2019t", LyricText.Decode(bytes));
    }

    [Fact]
    public void Utf8CutMidCharacter_KeepsTheRest()
    {
        var whole = Encoding.UTF8.GetBytes("日本語");

        // The cut 語 leaves E8 AA: two stray bytes against two UTF-8 letters, so still UTF-8, the stub as 1252 "èª".
        Assert.Equal("日本\u00E8\u00AA", LyricText.Decode(whole[..^1]));
    }

    [Fact]
    public void Windows1252_WithAnAccidentalUtf8Pair_IsStill1252()
    {
        // "CAFÉ” è le café": É (0xC9) then ” (0x94) happens to be valid UTF-8 (U+0254); the rest is not.
        byte[] cp1252 = [0x43, 0x41, 0x46, 0xC9, 0x94, 0x20, 0xE8, 0x20, 0x6C, 0x65, 0x20, 0x63, 0x61, 0x66, 0xE9];

        Assert.Equal("CAFÉ\u201D è le café", LyricText.Decode(cp1252));
    }
}
