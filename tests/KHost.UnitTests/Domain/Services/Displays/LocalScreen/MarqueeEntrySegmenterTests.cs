using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.IPC.SignalR.Contracts;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>One upcoming turn split into colored runs that read exactly as the plain marquee text.</summary>
public class MarqueeEntrySegmenterTests
{
    private static readonly UpNextEntry Turn = new() { Position = 2, Singer = "Ann", Title = "Jolene", Artist = "Dolly Parton" };

    private static readonly UpNextEntry NoSong = Turn with { Title = null, Artist = null };

    /// <summary>A singer with no song keeps their number, so the room sees who goes before them.</summary>
    [Fact]
    public void ComposeSegments_NothingQueued_ReadsAsTheDefaultNoSongFormat()
        => Assert.Equal(
            [("2", MarqueeSegmentKind.Other), (". ", MarqueeSegmentKind.Other), ("Ann", MarqueeSegmentKind.Singer)],
            Runs(NoSong, "{position}. {song} by {artist}"));

    [Fact]
    public void ComposeSegments_NothingQueuedWithTheVenuesOwnFormat_UsesIt()
        => Assert.Equal(
            [("Ann", MarqueeSegmentKind.Singer), (" is up at #", MarqueeSegmentKind.Other), ("2", MarqueeSegmentKind.Other)],
            Runs(NoSong, null, "{singer} is up at #{position}"));

    /// <summary>A song tag typed into the no-song wording has nothing to show, so it draws nothing.</summary>
    [Fact]
    public void ComposeSegments_NothingQueuedWithASongTagInItsFormat_DrawsNoSong()
        => Assert.Equal([("Ann", MarqueeSegmentKind.Singer), (" ", MarqueeSegmentKind.Other)], Runs(NoSong, null, "{singer} {song}"));

    /// <summary>The no-song wording never touches a singer who has a song.</summary>
    [Fact]
    public void ComposeSegments_ASongQueued_IgnoresTheNoSongFormat()
        => Assert.Equal(
            [("Jolene", MarqueeSegmentKind.Song), (" - ", MarqueeSegmentKind.Other), ("Ann", MarqueeSegmentKind.Singer)],
            Runs(Turn, "{song} - {singer}", "#{position} {singer}"));

    /// <summary>The two defaults read alike, the no-song one without the song.</summary>
    [Fact]
    public void TheDefaults_NumberEverySinger()
    {
        Assert.Equal("{position}. {song} - {singer}", MarqueeText.DefaultEntryFormat);
        Assert.Equal("{position}. {singer}", MarqueeText.DefaultNoSongFormat);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ComposeSegments_NoFormat_UsesTheDefaultPlaceSongThenSinger(string? format)
        => Assert.Equal(
            [("2", MarqueeSegmentKind.Other), (". ", MarqueeSegmentKind.Other), ("Jolene", MarqueeSegmentKind.Song), (" - ", MarqueeSegmentKind.Other), ("Ann", MarqueeSegmentKind.Singer)],
            Runs(Turn, format));

    /// <summary>Tags are found in whatever order and case the venue wrote them.</summary>
    [Fact]
    public void ComposeSegments_TagsInAnyOrderAndCase_AreRunsInReadingOrder()
        => Assert.Equal(
            [
                ("Ann", MarqueeSegmentKind.Singer),
                (" #", MarqueeSegmentKind.Other),
                ("2", MarqueeSegmentKind.Other),
                (": ", MarqueeSegmentKind.Other),
                ("Jolene", MarqueeSegmentKind.Song),
                (" by ", MarqueeSegmentKind.Other),
                ("Dolly Parton", MarqueeSegmentKind.Song),
            ],
            Runs(Turn, "{SINGER} #{Position}: {song} by {Artist}"));

    [Fact]
    public void ComposeSegments_NoArtistRecorded_DrawsNoEmptyRun()
        => Assert.Equal(
            [("Jolene", MarqueeSegmentKind.Song), (" (", MarqueeSegmentKind.Other), (")", MarqueeSegmentKind.Other)],
            Runs(Turn with { Artist = null }, "{song} ({artist})"));

    [Fact]
    public void ComposeSegments_FormatWithNoTags_IsOneRunOfItsText()
        => Assert.Equal([("Up next {unknown}", MarqueeSegmentKind.Other)], Runs(Turn, "Up next {unknown}"));

    /// <summary>A tag at the very start or end leaves no empty run beside it.</summary>
    [Fact]
    public void ComposeSegments_TagsBackToBack_AreOnlyTheirValues()
        => Assert.Equal(
            [("Jolene", MarqueeSegmentKind.Song), ("Ann", MarqueeSegmentKind.Singer)],
            Runs(Turn, "{song}{singer}"));

    [Fact]
    public void ComposeSegments_VeryLongName_IsKeptWholeInOneRun()
    {
        var name = new string('x', 5000);

        var runs = Runs(Turn with { Singer = name }, "{singer}");

        Assert.Equal([(name, MarqueeSegmentKind.Singer)], runs);
    }

    /// <summary>The colored runs and the plain wording can only ever differ in color.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{position}. {singer}: {song} - {artist}")]
    [InlineData("{ARTIST} / {Song} ({singer})")]
    [InlineData("no tags at all")]
    public void ComposeSegments_ReadTogether_AreTheMarqueeText(string? format)
    {
        foreach (var turn in new[] { Turn, Turn with { Artist = null }, Turn with { Title = null, Artist = null } })
        {
            Assert.Equal(
                MarqueeText.ComposeEntry(turn, format),
                string.Concat(MarqueeEntrySegmenter.ComposeSegments(turn, format).Select(s => s.Text)));
            Assert.Equal(
                MarqueeText.ComposeEntry(turn, format, "#{position} {singer} {song}"),
                string.Concat(MarqueeEntrySegmenter.ComposeSegments(turn, format, "#{position} {singer} {song}").Select(s => s.Text)));
        }
    }

    [Theory]
    [InlineData(MarqueeDividerShape.Dot, "•")]
    [InlineData(MarqueeDividerShape.Diamond, "◆")]
    [InlineData(MarqueeDividerShape.Star, "★")]
    [InlineData(MarqueeDividerShape.Slash, "/")]
    [InlineData(MarqueeDividerShape.Pipe, "|")]
    [InlineData(MarqueeDividerShape.Note, "♪")]
    [InlineData(MarqueeDividerShape.None, null)]
    public void ResolveGlyph_EachShape_IsItsGlyph(MarqueeDividerShape shape, string? glyph)
        => Assert.Equal(glyph, MarqueeEntrySegmenter.ResolveGlyph(shape));

    private static List<(string Text, MarqueeSegmentKind Kind)> Runs(UpNextEntry entry, string? format, string? noSongFormat = null)
        => MarqueeEntrySegmenter.ComposeSegments(entry, format, noSongFormat).Select(s => (s.Text, s.Kind)).ToList();
}
