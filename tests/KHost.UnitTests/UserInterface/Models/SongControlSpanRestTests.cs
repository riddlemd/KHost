using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

public class SongControlSpanRestTests
{
    [Fact]
    public void For_AtItsRest_PaintsNothing()
        => Assert.True(SongControlSpan.For(100, 0, 200, rest: 100).IsAtRest);

    [Fact]
    public void For_AboveItsRest_PaintsUpFromIt()
        => Assert.Equal(new SongControlSpan(0.5, 0.75, true, false), SongControlSpan.For(150, 0, 200, rest: 100));

    [Fact]
    public void For_BelowItsRest_PaintsDownToIt()
        => Assert.Equal(new SongControlSpan(0.25, 0.5, false, false), SongControlSpan.For(50, 0, 200, rest: 100));

    [Fact]
    public void For_NoRestGiven_RestsAtZero_AsBefore()
        => Assert.Equal(new SongControlSpan(0, 0.5, true, false), SongControlSpan.For(50, 0, 100));
}
