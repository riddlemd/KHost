using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

public class ShortVersionDisplayTests
{
    [Theory]
    [InlineData(113.81, "1:53")]
    [InlineData(476, "7:56")]
    [InlineData(0, "0:00")]
    [InlineData(-0.4, "0:00")]
    public void Time_IsMinutesAndSeconds(double seconds, string expected)
        => Assert.Equal(expected, ShortVersionDisplay.Time(seconds));
}
