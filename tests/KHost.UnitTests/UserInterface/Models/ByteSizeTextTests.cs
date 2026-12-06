using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

public class ByteSizeTextTests
{
    /// <summary>One decimal at most: the media browser used to say "1.23 MB" where the Plugins page said "1.2 MB".</summary>
    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(36_864, "36 KB")]
    [InlineData(1_294_336, "1.2 MB")]
    [InlineData(2_936_013, "2.8 MB")]
    [InlineData(5_368_709_120, "5 GB")]
    public void Format_UsesTheLargestWholeUnit_WithOneDecimalAtMost(long bytes, string expected)
        => Assert.Equal(expected, ByteSizeText.Format(bytes));
}
