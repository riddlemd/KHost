using KHost.Abstractions.Models;
using KHost.Common.Display;

namespace KHost.UnitTests.Common.Display;

/// <summary>The wording rules any display drawing a venue's marquee shares with the local screen.</summary>
public class MarqueeTextTests
{
    private static UpNextEntry Entry(string singer, string? title = null, string? artist = null, int position = 1)
        => new() { Position = position, Singer = singer, Title = title, Artist = artist };

    [Fact]
    public void ComposeEntry_NoFormat_ReadsPlaceSongThenSinger()
        => Assert.Equal("1. Africa - Ada", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), null));

    [Fact]
    public void ComposeEntry_EveryTag_IsReplacedWithoutRegardToCase()
        => Assert.Equal(
            "2. Africa by Toto (Ada)",
            MarqueeText.ComposeEntry(Entry("Ada", "Africa", "Toto", position: 2), "{Position}. {SONG} by {artist} ({singer})"));

    /// <summary>A format naming a song would promise one a singer with nothing queued does not have, so
    /// they read as the no-song format, which keeps their place in the queue.</summary>
    [Fact]
    public void ComposeEntry_NothingQueued_ReadsAsTheDefaultNoSongFormat()
        => Assert.Equal("3. Ada", MarqueeText.ComposeEntry(Entry("Ada", position: 3), "{song} - {singer}"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ComposeEntry_NothingQueuedAndNoNoSongFormat_UsesTheDefault(string? blank)
        => Assert.Equal("3. Ada", MarqueeText.ComposeEntry(Entry("Ada", position: 3), null, blank));

    [Fact]
    public void ComposeEntry_NothingQueued_UsesTheVenuesNoSongFormat()
        => Assert.Equal("#3 Ada ", MarqueeText.ComposeEntry(Entry("Ada", position: 3), null, "#{position} {singer} {song}"));

    [Fact]
    public void ComposeEntry_ASongQueued_IgnoresTheNoSongFormat()
        => Assert.Equal("Africa - Ada", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), "{song} - {singer}", "#{position} {singer}"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ComposeEntry_BlankFormat_UsesTheDefault(string blank)
        => Assert.Equal("1. Africa - Ada", MarqueeText.ComposeEntry(Entry("Ada", "Africa"), blank));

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
    public void ComposeMessage_ReadsHostName()
        => Assert.Equal("Mike hosts tonight! 3 singers", MarqueeText.ComposeMessage("{HOST-name} hosts tonight! {singers-count} singers", 3, 0, "Mike"));

    /// <summary>With no host picked the tag says nothing, and the space it leaves goes with it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ComposeMessage_NoHost_DropsTheTagAndItsSpace(string? noHost)
        => Assert.Equal("Tonight: karaoke!", MarqueeText.ComposeMessage("Tonight: {host-name} karaoke!", 0, 0, noHost));

    /// <summary>A name is one line on the band, like the rest of the message.</summary>
    [Fact]
    public void ComposeMessage_HostNameWithBreaks_IsOneLine()
        => Assert.Equal("Hosted by Mary Jo", MarqueeText.ComposeMessage("Hosted by {host-name}", 0, 0, "Mary\n  Jo"));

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
