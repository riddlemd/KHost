using KHost.Abstractions.Models.QueueRotation;
using KHost.Domain.Services.QueueRotation.Modifiers;

namespace KHost.UnitTests.Domain.Services.QueueRotation.Modifiers;

public class FirstTimeBoostModifierTests
{
    [Fact]
    public async Task FirstTimer_BoostedAheadOfRegulars()
    {
        var now = new DateTime(2026, 4, 28, 20, 0, 0, DateTimeKind.Utc);
        var regular = QueueRotationTestHelpers.User("Regular", lastSangOn: now.AddMinutes(-10));
        var firstTimer = QueueRotationTestHelpers.User("Newcomer");
        var anotherRegular = QueueRotationTestHelpers.User("Another", lastSangOn: now.AddMinutes(-5));

        var config = new QueueRotationConfig { FirstTimeBoostEnabled = true, FirstTimeBoostSlots = 1 };
        var ctx = QueueRotationTestHelpers.Context([regular, anotherRegular, firstTimer], config: config, now: now);

        var result = await new FirstTimeBoostModifier(new IdentityInnerStrategy()).ApplyAsync(ctx);

        Assert.Equal(regular.Id, result[0]);
        Assert.Equal(firstTimer.Id, result[1]);
        Assert.Equal(anotherRegular.Id, result[2]);
    }

    [Fact]
    public async Task ASingerWhoSangBeforeTonightsStart_IsBoosted()
    {
        // Tonight began at 4:00 am local (9:00 UTC); 3:00 am local belongs to last night's show.
        var tonight = new DateTime(2026, 5, 15, 9, 0, 0, DateTimeKind.Utc);
        var now = new DateTime(2026, 5, 16, 2, 0, 0, DateTimeKind.Utc);
        var regular = QueueRotationTestHelpers.User("Regular", lastSangOn: now.AddMinutes(-10));
        var returning = QueueRotationTestHelpers.User("Returning", lastSangOn: tonight.AddHours(-1));

        var config = new QueueRotationConfig { FirstTimeBoostEnabled = true, FirstTimeBoostSlots = 1 };
        var ctx = QueueRotationTestHelpers.Context([regular, returning], config: config, now: now, tonightStartedAt: tonight);

        var result = await new FirstTimeBoostModifier(new IdentityInnerStrategy()).ApplyAsync(ctx);

        Assert.Equal(new[] { returning.Id, regular.Id }, result);
    }

    [Fact]
    public async Task ASingerWhoSangBeforeMidnight_IsNotBoostedAfterIt()
    {
        // The show runs from 4:00 am local (9:00 UTC); the singer sang at 10 pm local (3:00 UTC) and
        // it is now 1 am: the same night, so not a first song.
        var tonight = new DateTime(2026, 5, 15, 9, 0, 0, DateTimeKind.Utc);
        var now = new DateTime(2026, 5, 16, 6, 0, 0, DateTimeKind.Utc);
        var regular = QueueRotationTestHelpers.User("Regular", lastSangOn: now.AddMinutes(-10));
        var earlier = QueueRotationTestHelpers.User("Earlier", lastSangOn: new DateTime(2026, 5, 16, 3, 0, 0, DateTimeKind.Utc));

        var config = new QueueRotationConfig { FirstTimeBoostEnabled = true, FirstTimeBoostSlots = 1 };
        var ctx = QueueRotationTestHelpers.Context([regular, earlier], config: config, now: now, tonightStartedAt: tonight);

        var result = await new FirstTimeBoostModifier(new IdentityInnerStrategy()).ApplyAsync(ctx);

        Assert.Equal(new[] { regular.Id, earlier.Id }, result);
    }

    [Fact]
    public async Task BoostDisabled_PassesThrough()
    {
        var firstTimer = QueueRotationTestHelpers.User("Newcomer");
        var regular = QueueRotationTestHelpers.User("Regular", lastSangOn: DateTime.UtcNow.AddMinutes(-5));
        var ctx = QueueRotationTestHelpers.Context([regular, firstTimer]);

        var result = await new FirstTimeBoostModifier(new IdentityInnerStrategy()).ApplyAsync(ctx);

        Assert.Equal(new[] { regular.Id, firstTimer.Id }, result);
    }
}
