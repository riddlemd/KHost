using KHost.Abstractions.Models.QueueRotation;
using KHost.Common.QueueRotation;

namespace KHost.UnitTests.Common.QueueRotation;

public class QueueRotationContextsTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 21, 0, 0, DateTimeKind.Utc);

    private readonly RotationSinger _ada = new() { Id = Guid.NewGuid(), LastSangOn = Now.AddMinutes(-30) };
    private readonly RotationSinger _ben = new() { Id = Guid.NewGuid() };
    private readonly RotationSinger _cy = new() { Id = Guid.NewGuid() };

    [Fact]
    public void SongsSungTonightBy_ASingerWithNoneCounted_IsZero()
    {
        var context = new QueueRotationContext { SongsSungTonight = new Dictionary<Guid, int> { [_ada.Id] = 2 } };

        Assert.Equal(2, context.SongsSungTonightBy(_ada.Id));
        Assert.Equal(0, context.SongsSungTonightBy(_ben.Id));
    }

    [Fact]
    public void MinutesWaitedBy_CountsFromTheirLastSong_AndANewSingerWaitsLongest()
    {
        var context = new QueueRotationContext { Now = Now };

        Assert.Equal(30, context.MinutesWaitedBy(_ada));
        Assert.True(context.MinutesWaitedBy(_ben) > context.MinutesWaitedBy(_ada));
    }

    [Fact]
    public void OrderWithFinishedSingerDropped_MovesOnlyTheFinishedSinger()
    {
        var context = new QueueRotationContext { Queue = [_ada, _ben, _cy], FinishedSingerId = _ada.Id };

        Assert.Equal([_ben.Id, _cy.Id, _ada.Id], context.OrderWithFinishedSingerDropped(DropPositionMode.End, fixedIndex: 0));
    }

    [Fact]
    public void OrderWithFinishedSingerDropped_OnAJoin_LeavesTheOrderAlone()
    {
        var context = new QueueRotationContext { Queue = [_ada, _ben, _cy], JoiningSingerId = _cy.Id };

        Assert.Equal([_ada.Id, _ben.Id, _cy.Id], context.OrderWithFinishedSingerDropped(DropPositionMode.End, fixedIndex: 0));
    }
}
