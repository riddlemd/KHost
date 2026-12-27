using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>The hourglass on a queue row: whole minutes, then "&lt;1m", red for the last two.</summary>
public class IdleCountdownDisplayTests
{
    [Theory]
    [InlineData(600, "10m")]
    [InlineData(241, "5m")]
    [InlineData(240, "4m")]
    [InlineData(200, "4m")]
    [InlineData(60, "1m")]
    [InlineData(59, "<1m")]
    [InlineData(0, "<1m")]
    public void Format_RoundsUpToWholeMinutes_ThenSaysUnderAMinute(int seconds, string expected)
        => Assert.Equal(expected, IdleCountdownDisplay.Format(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(240, "Leaves the queue in about 4 minutes unless they queue a song. Pin them to keep them.")]
    [InlineData(60, "Leaves the queue in about 1 minute unless they queue a song. Pin them to keep them.")]
    [InlineData(30, "Leaves the queue in under a minute unless they queue a song. Pin them to keep them.")]
    public void Describe_SaysWhatHappensAndHowToStopIt(int seconds, string expected)
        => Assert.Equal(expected, IdleCountdownDisplay.Describe(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(121, false)]
    [InlineData(120, true)]
    [InlineData(10, true)]
    public void IsSoon_ForTheLastTwoMinutes(int seconds, bool expected)
        => Assert.Equal(expected, IdleCountdownDisplay.IsSoon(TimeSpan.FromSeconds(seconds)));
}
