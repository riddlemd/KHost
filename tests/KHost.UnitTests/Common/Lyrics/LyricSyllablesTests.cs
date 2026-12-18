using KHost.Common.Lyrics;

namespace KHost.UnitTests.Common.Lyrics;

public class LyricSyllablesTests
{
    [Fact]
    public void EachWord_IsASyllable_CarryingTheSpaceBeforeIt()
    {
        var syllables = LyricSyllables.SpreadByLength(10, 13, "Hi there");

        Assert.Equal(["Hi", " there"], syllables.Select(s => s.Text));
    }

    [Fact]
    public void Words_ShareTheLinesTime_ByLength()
    {
        var syllables = LyricSyllables.SpreadByLength(10, 13, "Hi there");

        // "Hi" is 2 letters of 7.
        Assert.Equal(10, syllables[0].StartSeconds, 6);
        Assert.Equal(10 + 3 * 2.0 / 7, syllables[0].EndSeconds, 6);
        Assert.Equal(syllables[0].EndSeconds, syllables[1].StartSeconds, 6);
    }

    [Fact]
    public void TheLastWord_EndsExactlyOnTheLinesEnd()
    {
        var syllables = LyricSyllables.SpreadByLength(1.1, 7.3, "one two three four five six seven");

        Assert.Equal(7.3, syllables[^1].EndSeconds);
    }

    [Fact]
    public void RunsOfSpacing_CountAsOneSpace_AndTheEndsAreTrimmed()
    {
        var syllables = LyricSyllables.SpreadByLength(0, 1, "  Hello \t  world  ");

        Assert.Equal(["Hello", " world"], syllables.Select(s => s.Text));
    }

    [Fact]
    public void ALoneMark_StillGetsAMoment()
    {
        var syllables = LyricSyllables.SpreadByLength(0, 2, "Oh - yeah");

        Assert.Equal(3, syllables.Count);
        Assert.True(syllables[1].EndSeconds > syllables[1].StartSeconds);
    }

    [Fact]
    public void AnEndBeforeTheStart_IsReadAsTheStart()
    {
        var syllables = LyricSyllables.SpreadByLength(5, 4, "Back to front");

        Assert.All(syllables, s => Assert.Equal((5.0, 5.0), (s.StartSeconds, s.EndSeconds)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ALineWithNoWords_HasNoSyllables(string text)
        => Assert.Empty(LyricSyllables.SpreadByLength(0, 1, text));
}
