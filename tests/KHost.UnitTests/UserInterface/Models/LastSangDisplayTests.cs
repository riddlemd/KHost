using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>The header's "how long ago they sang": always time since, never a clock time.</summary>
public class LastSangDisplayTests
{
    [Theory]
    [InlineData(0, "just now")]
    [InlineData(59, "just now")]
    [InlineData(60, "1m ago")]
    [InlineData(45 * 60 + 59, "45m ago")]
    [InlineData(60 * 60, "1h ago")]
    [InlineData(80 * 60, "1h 20m ago")]
    [InlineData(23 * 3600 + 59 * 60, "23h 59m ago")]
    [InlineData(24 * 3600, "1d ago")]
    [InlineData(15 * 86400, "15d ago")]
    [InlineData(59 * 86400, "59d ago")]
    [InlineData(60 * 86400, "2mo ago")]
    [InlineData(364 * 86400, "11mo ago")]
    [InlineData(365 * 86400, "1y ago")]
    [InlineData(800 * 86400, "2y ago")]
    public void Format_IsTimeSince(int seconds, string expected)
        => Assert.Equal(expected, LastSangDisplay.Format(TimeSpan.FromSeconds(seconds)));

    /// <summary>A clock a little behind the database never shows a time in the future.</summary>
    [Fact]
    public void Format_AFewSecondsAhead_IsJustNow()
        => Assert.Equal("just now", LastSangDisplay.Format(TimeSpan.FromSeconds(-5)));

    [Theory]
    [InlineData(45 * 60, "Africa", "Toto", null, "Last sang 45 minutes ago: Africa (Toto)")]
    [InlineData(80 * 60, "Africa", null, null, "Last sang 1 hour 20 minutes ago: Africa")]
    [InlineData(30, "Africa", "Toto", null, "Last sang just now: Africa (Toto)")]
    [InlineData(15 * 86400, "Rosanna", "Toto", "Bar 21", "Last sang 15 days ago, at Bar 21: Rosanna (Toto)")]
    [InlineData(86400, null, null, null, "Last sang 1 day ago")]
    [InlineData(60 * 86400, "Rosanna", null, "Bar 21", "Last sang 2 months ago, at Bar 21: Rosanna")]
    public void Describe_SpellsItOut(int seconds, string? song, string? artist, string? venue, string expected)
        => Assert.Equal(expected, LastSangDisplay.Describe(TimeSpan.FromSeconds(seconds), song, artist, venue));
}
