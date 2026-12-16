using KHost.Abstractions.Models;
using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

public class LyricWordFilterTests
{
    private static List<LyricWordReplacement> Words(params (string Word, string Replacement)[] rows)
        => [.. rows.Select(r => new LyricWordReplacement { Word = r.Word, Replacement = r.Replacement })];

    private static readonly List<LyricWordReplacement> Darn = Words(("damn", "darn"));

    [Theory]
    [InlineData("damn", "darn")]
    [InlineData("Damn", "Darn")]
    [InlineData("DAMN", "DARN")]
    [InlineData("damn,", "darn,")]
    [InlineData("\"damn!\"", "\"darn!\"")]
    public void AListedWord_IsReplaced_InTheSungWordsCase_KeepingItsPunctuation(string sung, string shown)
        => Assert.Equal(shown, LyricWordFilter.Replace(sung, Darn));

    [Fact]
    public void ABlankReplacement_MasksTheWord_OnePerCharacter()
        => Assert.Equal("******!", LyricWordFilter.Replace("nigger!", Words(("nigger", ""))));

    [Theory]
    [InlineData("niiigggaaa")]
    [InlineData("n1gga")]
    [InlineData("n!gga")]
    [InlineData("nígga")]
    [InlineData("n-i-g-g-a")]
    [InlineData("niggas")]
    [InlineData("niggaz")]
    [InlineData("nigga's")]
    public void AListedWord_IsFound_StretchedOrInLookAlikesOrAsAPluralOrPossessive(string sung)
        => Assert.NotNull(LyricWordFilter.Replace(sung, Words(("nigga", ""))));

    [Theory]
    [InlineData("ass", "class")]
    [InlineData("ass", "assess")]
    [InlineData("ass", "as")]
    [InlineData("spic", "spices")]
    [InlineData("spic", "spicy")]
    [InlineData("nigger", "Niger")]
    [InlineData("fag", "fags-and")] // hyphenated into one token, it is a different word
    [InlineData("fuck", "fucking")]
    [InlineData("gook", "gok")]
    public void AWordThatIsNotTheListedOne_IsLeftAlone(string listed, string sung)
        => Assert.Null(LyricWordFilter.Replace(sung, Words((listed, ""))));

    [Fact]
    public void EsOnlyMakesAPlural_AfterAnSXZOrH()
    {
        Assert.NotNull(LyricWordFilter.Replace("asses", Words(("ass", ""))));
        Assert.NotNull(LyricWordFilter.Replace("spics", Words(("spic", ""))));
    }

    [Theory]
    [InlineData("fuck*", "fucking")]
    [InlineData("fuck*", "fucker")]
    [InlineData("fuck*", "fuck")]
    [InlineData("*fucker", "motherfucker")]
    [InlineData("*fuck*", "motherfucking")]
    public void AStar_TakesAnyStartOrEnding(string listed, string sung)
        => Assert.NotNull(LyricWordFilter.Replace(sung, Words((listed, ""))));

    [Theory]
    [InlineData("4")]
    [InlineData("$$")]
    [InlineData("!!!")]
    public void DigitsAndSymbolsAlone_AreNeverAWord(string sung)
        => Assert.Null(LyricWordFilter.Replace(sung, Words(("a", ""), ("ss", ""), ("i", ""))));

    [Fact]
    public void TheFirstMatchingRow_Wins()
        => Assert.Equal("one", LyricWordFilter.Replace("damn", Words(("damn", "one"), ("dam*", "two"))));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two words")]
    [InlineData("**")]
    public void ARowWithNoSingleWord_MatchesNothing(string listed)
        => Assert.Null(LyricWordFilter.Replace("two", Words((listed, "x"))));

    [Fact]
    public void AWordSungAcrossSyllables_IsReplacedAcrossThem_AtTheSameTimes()
    {
        var lyrics = Song(Line(("Hey ", 1, 2), ("nig", 2, 3), ("ga, ", 3, 4), ("hi", 4, 5)));

        var line = LyricWordFilter.Apply(lyrics, Words(("nigga", ""))).Pages[0].Lines[0];

        Assert.Equal(["Hey ", "***", "**, ", "hi"], line.Syllables.Select(s => s.Text));
        Assert.Equal(lyrics.Pages[0].Lines[0].Syllables.Select(s => (s.StartSeconds, s.EndSeconds)),
            line.Syllables.Select(s => (s.StartSeconds, s.EndSeconds)));
    }

    [Fact]
    public void AShortReplacementOverManySyllables_StillGivesEachALetter()
    {
        var lyrics = Song(Line(("da", 1, 2), ("a", 2, 3), ("amn ", 3, 4)));

        var line = LyricWordFilter.Apply(lyrics, Darn).Pages[0].Lines[0];

        Assert.Equal("darn ", string.Concat(line.Syllables.Select(s => s.Text)));
        Assert.All(line.Syllables, s => Assert.NotEmpty(s.Text));
    }

    [Fact]
    public void ALineWithNothingListed_IsTheSameLine_AndSoIsTheSong()
    {
        var lyrics = Song(Line(("Hello ", 1, 2), ("world", 2, 3)));

        Assert.Same(lyrics, LyricWordFilter.Apply(lyrics, Darn));
    }

    [Fact]
    public void EveryLineOfEveryPage_IsFiltered_LeavingTheRestAsItWas()
    {
        var lead = new LyricLeadIn(0.5, 10);
        var lyrics = new TimedLyrics
        {
            DurationSeconds = 10,
            Bounds = new LyricBox(0, 0, 100, 100),
            Pages =
            [
                new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 5, Lines = [Line(("damn ", 1, 2)) with { LeadIn = lead }] },
                new LyricPage { ShowFromSeconds = 5, ShowUntilSeconds = 9, Voice = "Lead", Lines = [Line(("so ", 6, 7), ("Damn", 7, 8))] },
            ],
        };

        var filtered = LyricWordFilter.Apply(lyrics, Darn);

        Assert.Equal("darn ", filtered.Pages[0].Lines[0].Syllables[0].Text);
        Assert.Same(lead, filtered.Pages[0].Lines[0].LeadIn);
        Assert.Equal("so Darn", string.Concat(filtered.Pages[1].Lines[0].Syllables.Select(s => s.Text)));
        Assert.Equal("Lead", filtered.Pages[1].Voice);
    }

    [Fact]
    public void TheBuiltInList_IsSingleWords_EachFindingItself()
    {
        var builtIn = LyricWordFilter.BuiltIn();

        Assert.NotEmpty(builtIn);
        Assert.All(builtIn, row =>
        {
            Assert.DoesNotContain(' ', row.Word);
            Assert.Equal("", row.Replacement);
            Assert.NotNull(LyricWordFilter.Replace(row.Word, builtIn));
        });
        Assert.True(LyricWordFilter.IsBuiltIn(builtIn));
    }

    // Words with an everyday meaning a song is likelier to use stay off the list a venue gets.
    [Theory]
    [InlineData("coon")]
    [InlineData("chink")]
    [InlineData("honky")]
    [InlineData("pansy")]
    [InlineData("sissy")]
    [InlineData("Niger")]
    [InlineData("spices")]
    public void TheBuiltInList_LeavesEverydayWordsAlone(string sung)
        => Assert.Null(LyricWordFilter.Replace(sung, LyricWordFilter.BuiltIn()));

    [Fact]
    public void AVenueWithNoListOfItsOwn_UsesTheBuiltInOne()
    {
        Assert.True(LyricWordFilter.IsBuiltIn(LyricWordFilter.WordsOf(new Venue.VenueSettings())));

        var own = new Venue.VenueSettings { LyricWordReplacements = new LyricWordReplacements { Words = Darn } };
        Assert.Same(own.LyricWordReplacements.Words, LyricWordFilter.WordsOf(own));
    }

    [Fact]
    public void AnEditedList_IsNotTheBuiltInOne()
    {
        var edited = LyricWordFilter.BuiltIn();
        edited[0].Replacement = "n-word";

        Assert.False(LyricWordFilter.IsBuiltIn(edited));
        Assert.False(LyricWordFilter.IsBuiltIn(edited.Skip(1).ToList()));
    }

    private static LyricLine Line(params (string Text, double Start, double End)[] syllables)
        => new() { Syllables = [.. syllables.Select(s => new LyricSyllable(s.Start, s.End, s.Text))] };

    private static TimedLyrics Song(LyricLine line) => new()
    {
        DurationSeconds = 10,
        Bounds = new LyricBox(0, 0, 100, 100),
        Pages = [new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 10, Lines = [line] }],
    };
}
