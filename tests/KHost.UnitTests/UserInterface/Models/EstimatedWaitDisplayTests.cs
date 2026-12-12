using KHost.Abstractions.Models;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>The queue's wait, at the precision the host chose. Steps always round up.</summary>
public class EstimatedWaitDisplayTests
{
    [Theory]
    [InlineData(EstimatedWaitRounding.Off, 1427, "23:47")]
    [InlineData(EstimatedWaitRounding.Minute, 1427, "24 min")]
    [InlineData(EstimatedWaitRounding.FiveMinutes, 1427, "25 min")]
    [InlineData(EstimatedWaitRounding.TenMinutes, 1427, "30 min")]
    [InlineData(EstimatedWaitRounding.FifteenMinutes, 1427, "30 min")]
    [InlineData(EstimatedWaitRounding.Rough, 1427, "~\u00BD hr")]
    public void Format_RoundsUpToTheChosenStep(EstimatedWaitRounding rounding, int seconds, string expected)
        => Assert.Equal(expected, EstimatedWaitDisplay.Format(TimeSpan.FromSeconds(seconds), rounding));

    [Theory]
    [InlineData(1200, "20 min")] // exactly on a step stays there
    [InlineData(1201, "30 min")] // a second over is the next step: never a shorter promise
    [InlineData(30, "10 min")]   // any wait at all is at least one step
    [InlineData(4500, "80 min")] // past an hour still counts in minutes
    public void Format_StepEdges(int seconds, string expected)
        => Assert.Equal(expected, EstimatedWaitDisplay.Format(TimeSpan.FromSeconds(seconds), EstimatedWaitRounding.TenMinutes));

    [Theory]
    [InlineData(300, "soon")]
    [InlineData(301, "~10 min")]
    [InlineData(900, "~15 min")]
    [InlineData(901, "~\u00BD hr")]
    [InlineData(2700, "~45 min")]
    [InlineData(3600, "~1 hr")]
    [InlineData(3601, "1 hr+")]
    public void Format_Rough_UsesUpwardBuckets(int seconds, string expected)
        => Assert.Equal(expected, EstimatedWaitDisplay.Format(TimeSpan.FromSeconds(seconds), EstimatedWaitRounding.Rough));

    [Fact]
    public void Describe_KeepsTheExactFigureBesideARoundedOne()
    {
        Assert.Equal("Estimated wait: 30 min (23:47)",
            EstimatedWaitDisplay.Describe(TimeSpan.FromSeconds(1427), EstimatedWaitRounding.TenMinutes));
        Assert.Equal("Estimated wait: 23:47",
            EstimatedWaitDisplay.Describe(TimeSpan.FromSeconds(1427), EstimatedWaitRounding.Off));
    }

    [Fact]
    public void EveryChoice_HasItsOwnLabel()
        => Assert.Equal(EstimatedWaitDisplay.Choices.Count,
            EstimatedWaitDisplay.Choices.Select(EstimatedWaitDisplay.Label).Distinct().Count());
}
