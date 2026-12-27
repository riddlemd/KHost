using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>Skip's per-singer count and steps: each skip since the singer last sang takes the next
/// step of the venue's list, the last one repeating; their song starting resets it; it lives in
/// memory only.</summary>
public sealed class SingerSkipsTests : IDisposable
{
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Venue _venue = new() { Name = "Room" };
    private readonly List<KHostUser> _waiting = [];
    private readonly Dictionary<Guid, int> _sung = [];
    private readonly SingerSkips _skips;
    private int _announced;

    public SingerSkipsTests()
    {
        _queue.Users.Returns(_ => _waiting.ToList());
        _venues.ReadSelectedVenueAsync().Returns(_ => _venue);
        _performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(_ => new Dictionary<Guid, int>(_sung));
        var services = new ServiceCollection().AddSingleton(_playback).BuildServiceProvider();
        _skips = new SingerSkips(_broker, _queue, _venues, _performances, Substitute.For<IShowNightClock>(), services,
            NullLogger<SingerSkips>.Instance);
        _broker.Subscribe<SingerSkipsChanged>(_ => Interlocked.Increment(ref _announced));
    }

    public void Dispose() => _skips.Dispose();

    private KHostUser Waiting(string name, int sungTonight = 0)
    {
        var user = new KHostUser { Id = Guid.NewGuid(), Name = name };
        _waiting.Add(user);
        if (sungTonight > 0) _sung[user.Id] = sungTonight;
        return user;
    }

    private void Steps(params SkipStep[] steps) => _venue.Settings.SkipSteps = new SkipSteps { Steps = [.. steps] };

    private static SkipStep Down(int places) => new() { Kind = SkipStepKind.Places, Places = places };

    private static SkipStep Of(SkipStepKind kind) => new() { Kind = kind };

    [Fact]
    public async Task Default_FirstSkip_IsDownOnePlace_AndIsCounted()
    {
        var ann = Waiting("Ann");
        Waiting("Ben");
        Waiting("Cy");

        var outcome = await _skips.SkipTopSingerAsync();

        await _queue.Received(1).MoveUserToIndexAsync(ann.Id, 1);
        Assert.Equal((1, SkipStepKind.Places, 1), (outcome!.SkipNumber, outcome.Step.Kind, outcome.Places));
        Assert.Equal(1, _skips.CountFor(ann.Id));
        Assert.Equal(1, Volatile.Read(ref _announced));
    }

    /// <summary>The default list: 1 place, behind the first who hasn't sung tonight, to the end; then the end again.</summary>
    [Fact]
    public async Task Default_SkipsTakeEachStepInTurn_ThenTheLastRepeats()
    {
        var ann = Waiting("Ann");
        Waiting("Ben", sungTonight: 1);
        var cy = Waiting("Cy");
        Waiting("Dee");
        Waiting("Eve");

        var outcomes = new List<SkipOutcome>();
        for (var i = 0; i < 4; i++)
            outcomes.Add((await _skips.SkipTopSingerAsync())!);

        Received.InOrder(() =>
        {
            _queue.MoveUserToIndexAsync(ann.Id, 1);
            _queue.MoveUserToIndexAsync(ann.Id, 2);
            _queue.MoveUserToIndexAsync(ann.Id, 4);
            _queue.MoveUserToIndexAsync(ann.Id, 4);
        });
        Assert.Equal([1, 2, 3, 4], outcomes.Select(o => o.SkipNumber));
        Assert.Equal(cy, outcomes[1].Behind);
        Assert.Equal(["moved down 1 place", "moved behind Cy", "moved to the end", "moved to the end"], outcomes.Select(SkipText.Did));
    }

    /// <summary>Behind the first singer after them who hasn't sung tonight, even when that is the very next one.</summary>
    [Fact]
    public async Task BehindFirstWhoHasNotSung_NextSingerHasNot_GoesJustBehindThem()
    {
        Steps(Of(SkipStepKind.BehindFirstWhoHasNotSung));
        var ann = Waiting("Ann");
        var ben = Waiting("Ben");
        Waiting("Cy", sungTonight: 2);

        var outcome = await _skips.SkipTopSingerAsync();

        await _queue.Received(1).MoveUserToIndexAsync(ann.Id, 1);
        Assert.Equal(ben, outcome!.Behind);
    }

    /// <summary>Everyone behind has sung tonight: nobody to go behind, so to the end.</summary>
    [Fact]
    public async Task BehindFirstWhoHasNotSung_EveryoneHasSung_GoesToTheEnd()
    {
        Steps(Of(SkipStepKind.BehindFirstWhoHasNotSung));
        var ann = Waiting("Ann");
        Waiting("Ben", sungTonight: 1);
        Waiting("Cy", sungTonight: 1);

        var outcome = await _skips.SkipTopSingerAsync();

        await _queue.Received(1).MoveUserToIndexAsync(ann.Id, 2);
        Assert.Null(outcome!.Behind);
        Assert.Equal("moved to the end", SkipText.Did(outcome));
    }

    [Fact]
    public async Task Remove_TakesThemOut_AndMovesNobody()
    {
        Steps(Of(SkipStepKind.Remove));
        var ann = Waiting("Ann");
        Waiting("Ben");

        var outcome = await _skips.SkipTopSingerAsync();

        await _queue.Received(1).RemoveUserAsync(ann.Id);
        await _queue.DidNotReceive().MoveUserToIndexAsync(Arg.Any<Guid>(), Arg.Any<int>());
        Assert.Equal("taken out of the queue", SkipText.Did(outcome!));
    }

    [Theory]
    [InlineData(3, 3, "moved down 3 places")]
    // Fewer behind than the places: the end is as far as there is.
    [InlineData(5, 3, "moved down 3 places")]
    public async Task Places_MovesThatFar_OrToTheEnd(int places, int expected, string did)
    {
        Steps(Down(places));
        var ann = Waiting("Ann");
        Waiting("Ben");
        Waiting("Cy");
        Waiting("Dee");

        var outcome = await _skips.SkipTopSingerAsync();

        await _queue.Received(1).MoveUserToIndexAsync(ann.Id, expected);
        Assert.Equal(did, SkipText.Did(outcome!));
    }

    /// <summary>A saved list that came back empty is read as the default, never "no step".</summary>
    [Fact]
    public async Task EmptySteps_ReadAsTheDefault()
    {
        _venue.Settings.SkipSteps = new SkipSteps();
        var ann = Waiting("Ann");
        Waiting("Ben");
        Waiting("Cy");

        Assert.Equal(SkipStepKind.Places, (await _skips.NextStepForAsync(ann.Id)).Kind);
        await _skips.SkipTopSingerAsync();
        await _queue.Received(1).MoveUserToIndexAsync(ann.Id, 1);
    }

    [Fact]
    public async Task NextStepFor_FollowsTheSingersCount()
    {
        Steps(Down(1), Of(SkipStepKind.Remove));
        var ann = Waiting("Ann");
        var ben = Waiting("Ben");

        Assert.Equal(SkipStepKind.Places, (await _skips.NextStepForAsync(ann.Id)).Kind);
        await _skips.SkipTopSingerAsync();

        Assert.Equal(SkipStepKind.Remove, (await _skips.NextStepForAsync(ann.Id)).Kind);
        Assert.Equal(SkipStepKind.Places, (await _skips.NextStepForAsync(ben.Id)).Kind);
    }

    /// <summary>Singing resets the count: the singer's song starting makes their next skip a first one.</summary>
    [Fact]
    public async Task TheirSongStarting_ResetsTheirCount_AndNobodyElses()
    {
        var ann = Waiting("Ann");
        var ben = Waiting("Ben");
        await _skips.SkipTopSingerAsync();
        _waiting.Reverse();
        await _skips.SkipTopSingerAsync();
        Assert.Equal((1, 1), (_skips.CountFor(ann.Id), _skips.CountFor(ben.Id)));

        _playback.CurrentPerformance.Returns(new Performance { SingerId = ann.Id });
        await _broker.PublishAsync(new PlaybackChanged());

        Assert.Equal((0, 1), (_skips.CountFor(ann.Id), _skips.CountFor(ben.Id)));
    }

    /// <summary>Taken out and added back the same run, they carry on where they were.</summary>
    [Fact]
    public async Task LeavingTheQueue_KeepsTheCount()
    {
        Steps(Of(SkipStepKind.Remove));
        var ann = Waiting("Ann");
        Waiting("Ben");

        await _skips.SkipTopSingerAsync();
        _waiting.Remove(ann);

        Assert.Equal(1, _skips.CountFor(ann.Id));
    }

    [Fact]
    public async Task NobodyBehind_NothingSkipped_NothingCounted()
    {
        var ann = Waiting("Ann");

        Assert.Null(await _skips.SkipTopSingerAsync());
        Assert.Equal(0, _skips.CountFor(ann.Id));
        await _queue.DidNotReceive().MoveUserToIndexAsync(Arg.Any<Guid>(), Arg.Any<int>());
    }

    /// <summary>The top singer's song is up (slot locked): nothing to skip, and no count.</summary>
    [Fact]
    public async Task TopSlotLocked_NothingSkipped_NothingCounted()
    {
        var ann = Waiting("Ann");
        Waiting("Ben");
        _queue.IsTopSlotLocked.Returns(true);

        Assert.Null(await _skips.SkipTopSingerAsync());
        Assert.Equal(0, _skips.CountFor(ann.Id));
    }

    [Fact]
    public void A_NewRun_StartsWithNoCounts()
    {
        var ann = Waiting("Ann");

        Assert.Equal(0, _skips.CountFor(ann.Id));
    }
}
