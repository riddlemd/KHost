using KHost.Abstractions.Models;
using KHost.Common.Display;

namespace KHost.UnitTests.Common.Display;

/// <summary>The wording rules any display drawing a venue's marquee shares with the local screen.</summary>
public class MarqueeTextTests
{
    private static UpNextEntry Entry(string singer, string? title = null, string? artist = null, int position = 1)
        => new() { Position = position, Singer = singer, Title = title, Artist = artist };

    [Fact]
    public void ComposeEntry_NoFormat_ReadsSongThenSinger()
        => Assert.Equal("Africa - Ada", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), null));

    [Fact]
    public void ComposeEntry_EveryTag_IsReplacedWithoutRegardToCase()
        => Assert.Equal(
            "2. Africa by Toto (Ada)",
            MarqueeText.ComposeEntry(Entry("Ada", "Africa", "Toto", position: 2), "{Position}. {SONG} by {artist} ({singer})"));

    /// <summary>A format naming a song would promise one a singer with nothing queued does not have.</summary>
    [Fact]
    public void ComposeEntry_NothingQueued_NamesTheSingerAlone()
        => Assert.Equal("Ada", MarqueeText.ComposeEntry(Entry("Ada"), "{song} - {singer}"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ComposeEntry_BlankFormat_UsesTheDefault(string blank)
        => Assert.Equal("Africa - Ada", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), blank));

    [Fact]
    public void ComposeEntry_NoArtist_LeavesThatTagEmpty()
        => Assert.Equal("Africa / ", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), "{song} / {artist}"));

    /// <summary>The count is the message's alone: in an entry it would repeat for every singer.</summary>
    [Fact]
    public void ComposeEntry_LeavesTheSingersCountTagAlone()
        => Assert.Equal("Ada {singers-count}", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), "{singer} {singers-count}"));

    [Fact]
    public void ComposeMessage_ReadsSingers_OnOneLine()
        => Assert.Equal("12 singers tonight! Add your name", MarqueeText.ComposeMessage("12 singers tonight!\n Add your name".Replace("12", "{singers-count}"), 12, 0));

    [Fact]
    public void ComposeMessage_ReadsSongs_BesideSingers()
        => Assert.Equal("3 singers, 7 songs to go", MarqueeText.ComposeMessage("{singers-count} singers, {SONGS-count} songs to go", 3, 7));

    /// <summary>Like the singers' count, the songs' is the message's alone.</summary>
    [Fact]
    public void ComposeEntry_LeavesTheSongsCountTagAlone()
        => Assert.Equal("Ada {songs-count}", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), "{singer} {songs-count}"));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void ComposeMessage_Blank_IsNoMessage(string? blank)
        => Assert.Null(MarqueeText.ComposeMessage(blank, 4, 9));

    [Fact]
    public void CollapseToOneLine_KeepsTheWordsAndLosesTheShape()
        => Assert.Equal("Happy hour until 8 ask", MarqueeText.CollapseToOneLine("  Happy hour\n\nuntil 8\task  "));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \n ")]
    public void CollapseToOneLine_Blank_IsNoMessage(string? blank)
        => Assert.Null(MarqueeText.CollapseToOneLine(blank));
}
