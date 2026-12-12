using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>The singer changeover modifier's choices, and how a value off them is honoured.</summary>
public class EstimatedWaitGapTests
{
    [Fact]
    public void Choices_AreOffThenHalfAMinuteToFive()
        => Assert.Equal([0, 30, 60, 90, 120, 180, 240, 300], EstimatedWaitGap.Choices);

    /// <summary>As App Settings read it: the nearest choice, the lower one on a tie.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(120, 120)]
    [InlineData(100, 90)]
    [InlineData(105, 90)]
    [InlineData(999, 300)]
    [InlineData(-30, 0)]
    public void NearestChoice_IsTheClosestOffered(int seconds, int expected)
        => Assert.Equal(expected, EstimatedWaitGap.NearestChoice(seconds));

    [Theory]
    [InlineData(0, "Off")]
    [InlineData(30, "30 seconds")]
    [InlineData(60, "1 minute")]
    [InlineData(90, "1\u00BD minutes")]
    [InlineData(180, "3 minutes")]
    public void Label_SaysTheChangeoverInWords(int seconds, string expected)
        => Assert.Equal(expected, EstimatedWaitGap.Label(seconds));
}
