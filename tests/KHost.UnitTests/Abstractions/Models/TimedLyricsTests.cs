using KHost.Abstractions.Models;

namespace KHost.UnitTests.Abstractions.Models;

// A provider that states no gaps must still hand a screen something it can walk without a null check.
public class TimedLyricsTests
{
    [Fact]
    public void CountIns_WhenNoneAreGiven_IsEmpty()
        => Assert.Empty(new TimedLyrics { DurationSeconds = 1, Bounds = new LyricBox(0, 0, 640, 360) }.CountIns);

    [Fact]
    public void LeadIn_WhenNoneIsGiven_IsNull()
        => Assert.Null(new LyricLine().LeadIn);

    /// <summary>A provider written before alignment existed draws as it always did.</summary>
    [Fact]
    public void Alignment_WhenNoneIsGiven_IsStart()
        => Assert.Equal(LyricAlignment.Start, new LyricLine().Alignment);

    /// <summary>A plugin compiles these as their numbers, and the screen reads them as numbers.</summary>
    [Fact]
    public void LyricAlignment_KeepsItsPublishedNumbers()
        => Assert.Equal([0, 1, 2], new[] { LyricAlignment.Start, LyricAlignment.Center, LyricAlignment.End }.Select(a => (int)a));

    [Fact]
    public void CountIn_WhenOnlyItsWindowAndPlaceAreGiven_HasNoCountdownNoColorsAndNoOutline()
    {
        var countIn = new LyricCountIn { StartSeconds = 1, EndSeconds = 20, Position = new LyricBox(60, 282.5, 520, 35) };

        Assert.Equal((0d, 0), (countIn.StepSeconds, countIn.Steps));
        Assert.Null(countIn.Active);
        Assert.Null(countIn.Inactive);
        Assert.Null(countIn.Border);
        Assert.Equal(0, countIn.BorderWidth);
    }
}
