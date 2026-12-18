using KHost.Abstractions.Models;
using KHost.Domain.Services.ShortMode;

namespace KHost.UnitTests.Domain.Services.ShortMode;

/// <summary>Song time against short time: a 100 s song starting at 10 s, jumping 40 → 60, with a
/// second jump at 70 → 80 switched off. Kept: 10–40 and 60–100, so 70 s long.</summary>
public class ShortTimelineTests
{
    private static ShortPlan Plan(bool introOn = true, bool firstCutOn = true, bool secondCutOn = false) => new()
    {
        RulesVersion = ShortModeRules.Version,
        AudioHash = "x",
        DurationSeconds = 100,
        Intro = new ShortIntro(10, introOn),
        Cuts = [new ShortCut(40, 60, 0.9, 0.5, firstCutOn), new ShortCut(70, 80, 0.9, 0.5, secondCutOn)],
    };

    [Fact]
    public void Of_KeepsWhatTheSwitchedOnEditsLeave()
        => Assert.Equal([new ShortStretch(10, 40), new ShortStretch(60, 100)], Plan().Timeline().Pieces);

    [Fact]
    public void Length_IsTheKeptPiecesTogether()
        => Assert.Equal(70, Plan().Timeline().Length);

    [Fact]
    public void Of_EverySwitchOff_IsTheWholeSong()
    {
        var timeline = Plan(introOn: false, firstCutOn: false).Timeline();

        Assert.True(timeline.IsFull);
        Assert.Equal(100, timeline.Length);
    }

    [Fact]
    public void Of_APlanWithNoEdits_IsTheWholeSong()
        => Assert.True(new ShortPlan { RulesVersion = 1, AudioHash = "x", DurationSeconds = 100 }.Timeline().IsFull);

    [Fact]
    public void IsFull_WithACut_IsFalse()
        => Assert.False(Plan(introOn: false).Timeline().IsFull);

    [Theory]
    [InlineData(5, 0)]      // before the trimmed intro: where the short version starts
    [InlineData(10, 0)]
    [InlineData(30, 20)]
    [InlineData(50, 30)]    // inside the cut: the seam
    [InlineData(60, 30)]
    [InlineData(75, 45)]    // inside the switched-off cut: it plays
    [InlineData(100, 70)]
    [InlineData(110, 80)]   // past the end runs on
    public void ToShort_MapsSongTimeOntoTheShortVersion(double song, double expected)
        => Assert.Equal(expected, Plan().Timeline().ToShort(song), 6);

    [Theory]
    [InlineData(0, 10)]
    [InlineData(20, 30)]
    [InlineData(30, 60)]    // the seam lands
    [InlineData(45, 75)]
    [InlineData(70, 100)]
    [InlineData(80, 110)]
    public void ToSong_MapsShortTimeBackToTheSong(double shortTime, double expected)
        => Assert.Equal(expected, Plan().Timeline().ToSong(shortTime), 6);

    [Fact]
    public void ToSong_BeforeZero_IsTheStart()
        => Assert.Equal(10, Plan().Timeline().ToSong(-3), 6);

    [Fact]
    public void EverySwitchOff_MapsEveryTimeToItself()
    {
        var full = Plan(introOn: false, firstCutOn: false).Timeline();

        Assert.Equal((42.5, 42.5), (full.ToShort(42.5), full.ToSong(42.5)));
    }

    [Fact]
    public void Remap_MovesTheWordsOntoShortTime()
    {
        var remapped = Plan().Timeline().Remap(Lyrics());

        var page = remapped.Pages[0];
        Assert.Equal((25.0, 35.0), (page.ShowFromSeconds, page.ShowUntilSeconds));
        Assert.Equal([(20.0, 21.0)], page.Lines[0].Syllables.Select(s => (s.StartSeconds, s.EndSeconds)));
        Assert.Equal([(32.0, 33.0)], page.Lines[1].Syllables.Select(s => (s.StartSeconds, s.EndSeconds)));
        Assert.Equal(29, page.Lines[1].LeadIn!.StartSeconds, 6);
        Assert.Equal("la", page.Lines[0].Syllables[0].Text);
    }

    [Fact]
    public void Remap_KeepsWhereEachLineSitsInItsBox()
        => Assert.Equal(
            [LyricAlignment.Start, LyricAlignment.Center],
            Plan().Timeline().Remap(Lyrics()).Pages[0].Lines.Select(line => line.Alignment));

    [Fact]
    public void Remap_ShortensTheSong()
        => Assert.Equal(70, Plan().Timeline().Remap(Lyrics()).DurationSeconds);

    /// <summary>A count-in wholly inside a cut has nothing left to count; one across the seam shrinks.</summary>
    [Fact]
    public void Remap_ACountInInsideACut_IsDropped_OneAcrossTheSeamShrinks()
        => Assert.Equal([(30.0, 32.0)], Plan().Timeline().Remap(Lyrics()).CountIns.Select(c => (c.StartSeconds, c.EndSeconds)));

    /// <summary>Bars inside a cut or before the trimmed intro are gone; the seam's bar is kept once.</summary>
    [Fact]
    public void Remap_KeepsOnlyTheBarsStillPlayed()
        => Assert.Equal([0.0, 2.0, 30.0, 32.0], Plan().Timeline().Remap(Lyrics()).Bars);

    [Fact]
    public void Remap_EverySwitchOff_IsTheSameLyrics()
    {
        var lyrics = Lyrics();

        Assert.Same(lyrics, Plan(introOn: false, firstCutOn: false).Timeline().Remap(lyrics));
    }

    private static TimedLyrics Lyrics() => new()
    {
        DurationSeconds = 100,
        Bounds = new LyricBox(0, 0, 100, 100),
        Bars = [8, 10, 12, 40, 50, 60, 62],
        Pages =
        [
            new LyricPage
            {
                ShowFromSeconds = 35,
                ShowUntilSeconds = 65,
                Lines =
                [
                    new LyricLine { Syllables = [new LyricSyllable(30, 31, "la")] },
                    new LyricLine { Syllables = [new LyricSyllable(62, 63, "da")], LeadIn = new LyricLeadIn(39, 0), Alignment = LyricAlignment.Center },
                ],
            },
        ],
        CountIns =
        [
            new LyricCountIn { StartSeconds = 45, EndSeconds = 58, Position = new LyricBox(0, 0, 1, 1) },
            new LyricCountIn { StartSeconds = 55, EndSeconds = 62, Position = new LyricBox(0, 0, 1, 1) },
        ],
    };
}
