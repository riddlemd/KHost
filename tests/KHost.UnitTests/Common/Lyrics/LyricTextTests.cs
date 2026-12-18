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
    public void BytesThatAreNotUtf8_AreReadAsLatin1()
        => Assert.Equal(Text, LyricText.Decode(Encoding.Latin1.GetBytes(Text)));

    [Fact]
    public void NoBytes_IsNoText()
        => Assert.Equal("", LyricText.Decode([]));
}
