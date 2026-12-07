using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services;
using KHost.Abstractions.Services.QueueRotation;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.QueueRotation;
using KHost.Domain.Services.QueueRotation.Modes;
using KHost.Abstractions.Messaging.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

public class SingerQueueServiceTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), $"khost-queue-cache-{Guid.NewGuid():N}");
    private readonly ICacheService _cacheService;
    private readonly IPerformanceService _performanceService;
    private readonly IUsersRepository _usersRepository = Substitute.For<IUsersRepository>();
    private readonly IPerformancesRepository _performancesRepository = Substitute.For<IPerformancesRepository>();
    private readonly IVenuesService _venuesService;
    private readonly IQueueRotationStrategyFactory _rotationFactory;
    private readonly Dictionary<Guid, KHostUser> _userDb = [];
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IShowNightClock _showNight = Substitute.For<IShowNightClock>();
    private readonly SingerQueueService _service;

    public SingerQueueServiceTests()
    {
        var analyticsCache = Substitute.For<IAnalyticsService>();
        _cacheService = new JsonFileCacheService(NullLogger<JsonFileCacheService>.Instance, analyticsCache, _cacheDir);
        _performanceService = Substitute.For<IPerformanceService>();
        _venuesService = Substitute.For<IVenuesService>();

        _performanceService.CreateAndEnqueueAsync(Arg.Any<Performance>())
            .Returns(args => Task.FromResult<Performance?>((Performance)args[0]));

        _usersRepository.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(args => Task.FromResult(ReadFromUserDb((IEnumerable<Guid>)args[0])));
        _performancesRepository.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, DateTime>());

        _rotationFactory = Substitute.For<IQueueRotationStrategyFactory>();

        _performanceService.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>())
            .Returns(new Dictionary<Guid, int>());
        _performanceService.ReadBySingerIdAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<PerformanceFilter>(), Arg.Any<DateTime?>())
            .Returns(new PaginatedResult<Performance>());

        // Rotation runs on every add and finish; identity keeps non-rotation tests order-stable.
        StubStrategy(ctx => ctx.Queue.Select(u => u.Id).ToList());

        var analyticsQueue = Substitute.For<IAnalyticsService>();
        _service = new SingerQueueService(NullLogger<SingerQueueService>.Instance, _cacheService, _performanceService, _usersRepository, _performancesRepository, _venuesService, analyticsQueue, _rotationFactory, _showNight, _broker);
    }

    private List<KHostUser> ReadFromUserDb(IEnumerable<Guid> ids)
        => [.. ids.Where(_userDb.ContainsKey).Select(id => _userDb[id])];

    private void StubStrategy(Func<QueueRotationContext, IReadOnlyList<Guid>> strategy)
    {
        var stub = Substitute.For<IQueueRotationStrategy>();
        stub.ApplyAsync(Arg.Any<QueueRotationContext>())
            .Returns(args => Task.FromResult(strategy((QueueRotationContext)args[0])));

        _rotationFactory.Resolve(Arg.Any<QueueRotationConfig>()).Returns(stub);
    }

    public void Dispose()
    {
        // First, so a prune still writing the queue has finished before its directory goes.
        _service.Dispose();

        if (Directory.Exists(_cacheDir))
            Directory.Delete(_cacheDir, recursive: true);
    }

    [Fact]
    public void NewService_StartsEmpty()
    {
        Assert.Empty(_service.Users);
        Assert.Null(_service.SelectedUserId);
        Assert.Null(_service.SelectedUser);
    }

    [Fact]
    public async Task AddUserAsync_AddsUserById()
    {
        var user = await EnqueueAsync("Alice");

        Assert.Single(_service.Users);
        Assert.Equal("Alice", user.Name);
        Assert.NotEqual(Guid.Empty, user.Id);
    }

    [Fact]
    public async Task AddUserAsync_AnnouncesSingerQueueChanged()
    {
        var raised = false;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => raised = true);

        await EnqueueAsync("Alice");

        Assert.True(raised);
    }

    [Fact]
    public async Task RemoveUserAsync_RemovesUser()
    {
        var alice = await EnqueueAsync("Alice");

        await _service.RemoveUserAsync(alice.Id);

        Assert.Empty(_service.Users);
    }

    [Fact]
    public async Task RemoveUserAsync_ClearsSelection_IfRemovingSelected()
    {
        var alice = await EnqueueAsync("Alice");
        await _service.SelectUserAsync(alice.Id);

        await _service.RemoveUserAsync(alice.Id);

        Assert.Null(_service.SelectedUserId);
    }

    [Fact]
    public async Task SelectUserAsync_SetsSelectedId()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");

        await _service.SelectUserAsync(bob.Id);

        Assert.Equal(bob.Id, _service.SelectedUserId);
        Assert.Equal("Bob", _service.SelectedUser!.Name);
    }

    /// <summary>The idle-singer rule spares only a singer the host chose: the queue's own pick of
    /// its first singer after a song is not one, until the host clicks or moves them.</summary>
    [Fact]
    public async Task HostSelectedUserId_IsTheHostsChoice_NotTheQueuesPickAfterASong()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");

        await _service.SelectUserAsync(bob.Id);
        Assert.Equal(bob.Id, _service.HostSelectedUserId);

        await _service.RotateQueueAsync(bob.Id);
        Assert.Equal(alice.Id, _service.SelectedUserId);
        Assert.Null(_service.HostSelectedUserId);

        await _service.SelectUserAsync(alice.Id);
        Assert.Equal(alice.Id, _service.HostSelectedUserId);

        await _service.RotateQueueAsync(bob.Id);
        await _service.MoveUserUpAsync(bob.Id);
        Assert.Equal(bob.Id, _service.HostSelectedUserId);

        await _service.RotateQueueAsync(bob.Id);
        await _service.MoveUserDownAsync(alice.Id);
        Assert.Equal(alice.Id, _service.HostSelectedUserId);
    }

    [Fact]
    public async Task MoveUserUpAsync_SwapsWithPrevious()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        await _service.MoveUserUpAsync(b.Id);

        Assert.Equal(b.Id, _service.Users[0].Id);
        Assert.Equal(a.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserUpAsync_DoesNothing_ForFirst()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        await _service.MoveUserUpAsync(a.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserDownAsync_SwapsWithNext()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        await _service.MoveUserDownAsync(a.Id);

        Assert.Equal(b.Id, _service.Users[0].Id);
        Assert.Equal(a.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserDownAsync_DoesNothing_ForLast()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        await _service.MoveUserDownAsync(b.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserToStartAsync_MovesToFirst()
    {
        await EnqueueAsync("A");
        await EnqueueAsync("B");
        var c = await EnqueueAsync("C");

        await _service.MoveUserToStartAsync(c.Id);

        Assert.Equal(c.Id, _service.Users[0].Id);
        Assert.Equal(3, _service.Users.Count);
    }

    [Fact]
    public async Task MoveUserUpAsync_BlockedFromIndex1_WhenTopSlotLockedForOther()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        _service.LockTopSlot();

        await _service.MoveUserUpAsync(b.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserUpAsync_AllowedFromIndex2_WhenTopSlotLocked()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");
        var c = await EnqueueAsync("C");

        _service.LockTopSlot();

        await _service.MoveUserUpAsync(c.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(c.Id, _service.Users[1].Id);
        Assert.Equal(b.Id, _service.Users[2].Id);
    }

    [Fact]
    public async Task MoveUserUpAsync_BlockedForLockedUser_Itself()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        _service.LockTopSlot();

        await _service.MoveUserUpAsync(b.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    /// <summary>Regression: MoveUserDownAsync had no idx==0 guard, so the locked top singer
    /// could be pushed out of the slot MoveUserUpAsync refuses to let anyone else take.</summary>
    [Fact]
    public async Task MoveUserDownAsync_BlockedForLockedUser_AtTop()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        _service.LockTopSlot();

        await _service.MoveUserDownAsync(a.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserToStartAsync_Blocked_WhenTopSlotLockedForOther()
    {
        var a = await EnqueueAsync("A");
        await EnqueueAsync("B");
        var c = await EnqueueAsync("C");

        _service.LockTopSlot();

        await _service.MoveUserToStartAsync(c.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(c.Id, _service.Users[2].Id);
    }

    [Fact]
    public async Task MoveUserToStartAsync_BlockedForLockedUser_Itself()
    {
        var a = await EnqueueAsync("A");
        await EnqueueAsync("B");
        var c = await EnqueueAsync("C");

        _service.LockTopSlot();

        await _service.MoveUserToStartAsync(c.Id);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(c.Id, _service.Users[2].Id);
    }

    [Fact]
    public async Task UnlockTopSlot_ReleasesGuard()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        _service.LockTopSlot();
        _service.UnlockTopSlot();

        await _service.MoveUserUpAsync(b.Id);

        Assert.Equal(b.Id, _service.Users[0].Id);
        Assert.Equal(a.Id, _service.Users[1].Id);
        Assert.False(_service.IsTopSlotLocked);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_MovesUserToSpecifiedPosition()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");
        var c = await EnqueueAsync("C");

        await _service.MoveUserToIndexAsync(c.Id, 0);

        Assert.Equal(c.Id, _service.Users[0].Id);
        Assert.Equal(a.Id, _service.Users[1].Id);
        Assert.Equal(b.Id, _service.Users[2].Id);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_ClampsIndexToValidRange()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        await _service.MoveUserToIndexAsync(a.Id, 99);

        Assert.Equal(b.Id, _service.Users[0].Id);
        Assert.Equal(a.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_DoesNothing_WhenUserNotInQueue()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        await _service.MoveUserToIndexAsync(Guid.NewGuid(), 0);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_DoesNotMoveToZero_WhenTopSlotLocked()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        _service.LockTopSlot();
        await _service.MoveUserToIndexAsync(b.Id, 0);

        Assert.Equal(a.Id, _service.Users[0].Id);
        Assert.Equal(b.Id, _service.Users[1].Id);
    }

    [Fact]
    public async Task ClearAsync_ClearsQueueAndDelegatesPerformanceDelete_WhenVenueSettingIsTrue()
    {
        _venuesService.ReadSelectedVenueAsync()
            .Returns(new Venue { Name = "Test", Settings = new Venue.VenueSettings { ClearQueueOnClose = true } });

        await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");

        await _service.ClearAsync();

        Assert.Null(_service.SelectedUserId);
        await _performanceService.Received(1).DeleteAllQueuedAsync();
    }

    [Fact]
    public async Task ClearAsync_DoesNothing_WhenVenueSettingIsFalse()
    {
        _venuesService.ReadSelectedVenueAsync()
            .Returns(new Venue { Name = "Test", Settings = new Venue.VenueSettings { ClearQueueOnClose = false } });

        await EnqueueAsync("Alice");

        await _service.ClearAsync();

        Assert.Single(_service.Users);
        await _performanceService.DidNotReceive().DeleteAllQueuedAsync();
    }

    private void VenueClosesWith(bool clearQueue, bool? clearSongs = null, bool removeUnsung = false)
        => _venuesService.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "Test",
            Settings = new Venue.VenueSettings
            {
                ClearQueueOnClose = clearQueue,
                ClearQueuedSongsOnClose = clearSongs,
                RemoveUnsungSingersOnClose = removeUnsung,
            },
        });

    // The point of the split: tonight's sign-ups keep their songs for next time without the order.
    [Fact]
    public async Task ClearAsync_QueueClearedButSongsKept_LeavesTheSongs()
    {
        VenueClosesWith(clearQueue: true, clearSongs: false);
        await EnqueueAsync("Alice");

        await _service.ClearAsync();

        Assert.Null(_service.SelectedUserId);
        await _performanceService.DidNotReceive().DeleteAllQueuedAsync();
    }

    [Fact]
    public async Task ClearAsync_QueueKeptButSongsCleared_ClearsOnlyTheSongs()
    {
        VenueClosesWith(clearQueue: false, clearSongs: true);
        await EnqueueAsync("Alice");

        await _service.ClearAsync();

        Assert.Single(_service.Users);
        await _performanceService.Received(1).DeleteAllQueuedAsync();
    }

    [Fact]
    public async Task ClearAsync_RemovingUnsungSingersIsOff_RemovesNobody()
    {
        VenueClosesWith(clearQueue: true);

        await _service.ClearAsync();

        await _usersRepository.DidNotReceive().DeleteUnsungAsync(Arg.Any<IReadOnlyCollection<Guid>>());
    }

    // Afterwards, or a singer whose only songs were cleared tonight would still count as having some.
    [Fact]
    public async Task ClearAsync_RemovingUnsungSingers_RunsAfterTheSongsAreCleared()
    {
        VenueClosesWith(clearQueue: true, clearSongs: true, removeUnsung: true);

        await _service.ClearAsync();

        Received.InOrder(() =>
        {
            _performanceService.DeleteAllQueuedAsync();
            _usersRepository.DeleteUnsungAsync(Arg.Any<IReadOnlyCollection<Guid>>());
        });
    }

    // A kept queue holding the id of a deleted singer would resolve to nobody.
    [Fact]
    public async Task ClearAsync_QueueKept_SparesTheSingersStillInIt()
    {
        VenueClosesWith(clearQueue: false, clearSongs: true, removeUnsung: true);
        await EnqueueAsync("Alice");
        var alice = _service.Users.Single().Id;

        await _service.ClearAsync();

        await _usersRepository.Received(1).DeleteUnsungAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(keep => keep.SequenceEqual(new[] { alice })));
    }

    [Fact]
    public async Task ClearAsync_QueueCleared_SparesNobodyForBeingQueued()
    {
        VenueClosesWith(clearQueue: true, clearSongs: true, removeUnsung: true);
        await EnqueueAsync("Alice");

        await _service.ClearAsync();

        await _usersRepository.Received(1).DeleteUnsungAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(keep => keep.Count == 0));
    }

    // A kept queue and a shutdown that never reached the clear otherwise leave the same log.
    [Fact]
    public async Task ClearAsync_NoVenueSelected_SaysTheQueueWasKept()
    {
        var log = new RecordingLogger();
        var service = new SingerQueueService(log, _cacheService, _performanceService, _usersRepository, _performancesRepository,
            _venuesService, Substitute.For<IAnalyticsService>(), _rotationFactory, Substitute.For<IShowNightClock>(), _broker);
        _venuesService.ReadSelectedVenueAsync().Returns((Venue?)null);

        await service.ClearAsync();

        Assert.Contains("Singer queue kept on close: no venue is selected", log.Messages);
        await _performanceService.DidNotReceive().DeleteAllQueuedAsync();
    }

    [Fact]
    public async Task ClearAsync_VenueKeepsItsQueue_SaysSo()
    {
        var log = new RecordingLogger();
        var service = new SingerQueueService(log, _cacheService, _performanceService, _usersRepository, _performancesRepository,
            _venuesService, Substitute.For<IAnalyticsService>(), _rotationFactory, Substitute.For<IShowNightClock>(), _broker);
        _venuesService.ReadSelectedVenueAsync()
            .Returns(new Venue { Name = "Test", Settings = new Venue.VenueSettings { ClearQueueOnClose = false } });

        await service.ClearAsync();

        Assert.Contains("Singer queue kept on close: venue Test keeps its queue", log.Messages);
        await _performanceService.DidNotReceive().DeleteAllQueuedAsync();
    }

    [Fact]
    public async Task InitializeAsync_DoesNothing_WhenCacheIsEmpty()
    {
        var fresh = CreateFreshService();

        await fresh.InitializeAsync();

        Assert.Empty(fresh.Users);
        Assert.Null(fresh.SelectedUserId);
    }

    [Fact]
    public async Task InitializeAsync_RestoresQueueFromCache()
    {
        await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");

        var fresh = CreateFreshService();
        await fresh.InitializeAsync();

        Assert.Equal(2, fresh.Users.Count);
    }

    [Fact]
    public async Task InitializeAsync_RestoresSelectedUserFromCache()
    {
        var alice = await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");
        await _service.SelectUserAsync(alice.Id);

        var fresh = CreateFreshService();
        await fresh.InitializeAsync();

        Assert.Equal(alice.Id, fresh.SelectedUserId);
    }

    private SingerQueueService CreateFreshService() => new(
        NullLogger<SingerQueueService>.Instance,
        _cacheService,
        _performanceService,
        _usersRepository,
        _performancesRepository,
        _venuesService,
        Substitute.For<IAnalyticsService>(),
        _rotationFactory,
        _showNight,
        _broker);

    [Fact]
    public async Task RotateQueueAsync_DefaultConfig_MovesFinishedSingerToEndAndSelectsFirst()
    {
        // Real fifo strategy: no venue config at all must behave like classic rotation.
        var service = CreateServiceWithRealFifo();
        var alice = await EnqueueUserOnAsync(service, "Alice");
        var bob = await EnqueueUserOnAsync(service, "Bob");

        await service.RotateQueueAsync(alice.Id);

        Assert.Equal([bob.Id, alice.Id], service.Users.Select(u => u.Id));
        Assert.Equal(bob.Id, service.SelectedUserId);
    }

    [Fact]
    public async Task RotateQueueAsync_FifoLeavesQueueDropPosition_RemovesFinishedSinger()
    {
        _venuesService.ReadSelectedVenueAsync().Returns(new Venue
        {
            Id = Guid.NewGuid(),
            Name = "Test Venue",
            Settings = new Venue.VenueSettings
            {
                QueueRotation = new QueueRotationConfig { DropPosition = DropPositionMode.LeavesQueue },
            },
        });
        var service = CreateServiceWithRealFifo();
        var alice = await EnqueueUserOnAsync(service, "Alice");
        var bob = await EnqueueUserOnAsync(service, "Bob");

        await service.RotateQueueAsync(alice.Id);

        Assert.Equal([bob.Id], service.Users.Select(u => u.Id));
        Assert.Equal(bob.Id, service.SelectedUserId);
    }

    [Fact]
    public async Task RotateQueueAsync_CountsSongsSungTonight_FromTheShowNightsStart()
    {
        // 4:00 am the morning before, as the clock reports it: a show past midnight is one night.
        var tonight = new DateTime(2026, 5, 15, 9, 0, 0, DateTimeKind.Utc);
        _showNight.TonightStartedAtUtc().Returns(tonight);
        QueueRotationContext? seen = null;
        StubStrategy(ctx => { seen = ctx; return ctx.Queue.Select(u => u.Id).ToList(); });
        var alice = await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");
        _performanceService.ClearReceivedCalls();

        await _service.RotateQueueAsync(alice.Id);

        await _performanceService.Received().CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), tonight);
        await _performanceService.DidNotReceive().CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Is<DateTime>(d => d != tonight));
        Assert.Equal(tonight, seen?.TonightStartedAt);
    }

    [Fact]
    public async Task RotateQueueAsync_AppliesStrategyOrderAndSelectsFirst()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");
        var carol = await EnqueueAsync("Carol");
        StubStrategy(ctx => ctx.Queue.Select(u => u.Id).Reverse().ToList());

        await _service.RotateQueueAsync(alice.Id);

        Assert.Equal([carol.Id, bob.Id, alice.Id], _service.Users.Select(u => u.Id));
        Assert.Equal(carol.Id, _service.SelectedUserId);
    }

    [Fact]
    public async Task RotateQueueAsync_StrategyDropsFinishedSinger_SingerLeavesQueue()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");
        StubStrategy(ctx => ctx.Queue.Select(u => u.Id).Where(id => id != ctx.FinishedSingerId).ToList());

        await _service.RotateQueueAsync(alice.Id);

        Assert.Equal([bob.Id], _service.Users.Select(u => u.Id));
    }

    /// <summary>Regression: ApplyOrder emptying the queue used to make selecting the first singer
    /// return before NotifyAsync ran, so the singer leaving was never saved or announced.</summary>
    [Fact]
    public async Task RotateQueueAsync_LastSingerFinishes_AnnouncesAndPersistsEmptyQueue()
    {
        var alice = await EnqueueAsync("Alice");
        StubStrategy(ctx => ctx.Queue.Select(u => u.Id).Where(id => id != ctx.FinishedSingerId).ToList());
        var raised = false;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => raised = true);

        await _service.RotateQueueAsync(alice.Id);

        Assert.True(raised);
        Assert.Empty(_service.Users);
        Assert.Null(_service.SelectedUserId);

        // The stale cache would still name Alice; a fresh service reading it back must agree
        // the queue is empty rather than repopulating from what was never saved.
        var fresh = CreateFreshService();
        await fresh.InitializeAsync();
        Assert.Empty(fresh.Users);
    }

    [Fact]
    public async Task RotateQueueAsync_StrategyDropsOtherSingerAndInventsIds_QueueSanitized()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");
        var carol = await EnqueueAsync("Carol");
        // Keeps the finished singer but drops Carol, duplicates Bob, and invents an id.
        StubStrategy(_ => [Guid.NewGuid(), bob.Id, bob.Id, alice.Id]);

        await _service.RotateQueueAsync(alice.Id);

        Assert.Equal([bob.Id, alice.Id, carol.Id], _service.Users.Select(u => u.Id));
    }

    [Fact]
    public async Task RotateQueueAsync_StrategyThrows_OrderUnchanged()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");
        var stub = Substitute.For<IQueueRotationStrategy>();
        stub.ApplyAsync(Arg.Any<QueueRotationContext>())
            .Returns<Task<IReadOnlyList<Guid>>>(_ => throw new InvalidOperationException("plugin bug"));
        _rotationFactory.Resolve(Arg.Any<QueueRotationConfig>()).Returns(stub);

        await _service.RotateQueueAsync(alice.Id);

        Assert.Equal([alice.Id, bob.Id], _service.Users.Select(u => u.Id));
    }

    [Fact]
    public async Task AddUserAsync_AppliesJoinPlacement()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");
        StubStrategy(ctx => ctx.JoiningSingerId is { } joiner
            ? [joiner, .. ctx.Queue.Select(u => u.Id).Where(id => id != joiner)]
            : ctx.Queue.Select(u => u.Id).ToList());

        var carol = await EnqueueAsync("Carol");

        Assert.Equal([carol.Id, alice.Id, bob.Id], _service.Users.Select(u => u.Id));
    }

    private SingerQueueService CreateServiceWithRealFifo() => new(
        NullLogger<SingerQueueService>.Instance,
        _cacheService,
        _performanceService,
        _usersRepository,
        _performancesRepository,
        _venuesService,
        Substitute.For<IAnalyticsService>(),
        new QueueRotationStrategyFactory([new FifoStrategy()]),
        _showNight,
        _broker);

    /// <summary>An unresolvable id must be dropped, or the count disagrees with the rotation.</summary>
    [Fact]
    public async Task UsersChanged_ASingerWasDeleted_LeavesTheQueue()
    {
        var alice = await EnqueueAsync("Alice");
        var bob = await EnqueueAsync("Bob");

        _userDb.Remove(bob.Id);
        _broker.Announce(new UsersChanged());

        await WaitForQueueAsync(() => _service.Users.Count == 1);

        Assert.Equal(alice.Id, Assert.Single(_service.Users).Id);
    }

    /// <summary>A prune runs detached off the broker; disposing must wait out its save rather than
    /// return while it still writes the queue file, which is what a teardown then collides with.</summary>
    [Fact]
    public async Task Dispose_WhileAPruneIsStillSaving_WaitsForTheSave()
    {
        var cache = new GatedCache();
        var service = new SingerQueueService(NullLogger<SingerQueueService>.Instance, cache, _performanceService, _usersRepository, _performancesRepository,
            _venuesService, Substitute.For<IAnalyticsService>(), _rotationFactory, Substitute.For<IShowNightClock>(), _broker);
        var bob = new KHostUser { Id = Guid.NewGuid(), Name = "Bob" };
        _userDb[bob.Id] = bob;
        await service.AddUserAsync(bob.Id);

        cache.Saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _userDb.Remove(bob.Id);
        _broker.Announce(new UsersChanged());
        for (var i = 0; i < 200 && service.Users.Count != 0; i++) await Task.Delay(10);
        Assert.Empty(service.Users);

        var disposing = Task.Run(service.Dispose);
        await Task.Delay(150);
        Assert.False(disposing.IsCompleted, "Dispose returned while the prune was still saving");

        cache.Saving.SetResult();
        Assert.Same(disposing, await Task.WhenAny(disposing, Task.Delay(5000)));
    }

    private sealed class RecordingLogger : ILogger<SingerQueueService>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (Messages) Messages.Add(formatter(state, exception));
        }
    }

    /// <summary>Saves complete at once until a test arms <see cref="Saving"/> to hold them.</summary>
    private sealed class GatedCache : ICacheService
    {
        public TaskCompletionSource? Saving { get; set; }

        public Task<T?> LoadAsync<T>(string key) => Task.FromResult<T?>(default);

        public Task SaveAsync<T>(string key, T state) => Saving?.Task ?? Task.CompletedTask;
    }

    /// <summary>Waiting performances are deleted, not left standing; nobody can sing them now.</summary>
    [Fact]
    public async Task UsersChanged_ASingerWasDeleted_TakesTheirWaitingSongsWithThem()
    {
        var bob = await EnqueueAsync("Bob");
        var waiting = new Performance { Id = Guid.NewGuid(), SingerId = bob.Id, MediaId = Guid.NewGuid() };

        _performanceService
            .ReadBySingerIdAsync(bob.Id, Arg.Any<int>(), Arg.Any<int>(), PerformanceFilter.Queued, Arg.Any<DateTime?>())
            .Returns(new PaginatedResult<Performance> { Items = [waiting] });

        _userDb.Remove(bob.Id);
        _broker.Announce(new UsersChanged());

        await WaitForQueueAsync(() => _service.Users.Count == 0);

        await _performanceService.Received(1).DeleteAsync(waiting.Id);
    }

    [Fact]
    public async Task UsersChanged_TheSelectedSingerWasDeleted_LeavesNobodySelected()
    {
        var bob = await EnqueueAsync("Bob");
        await _service.SelectUserAsync(bob.Id);

        _userDb.Remove(bob.Id);
        _broker.Announce(new UsersChanged());

        await WaitForQueueAsync(() => _service.SelectedUserId is null);

        Assert.Null(_service.SelectedUserId);
    }

    /// <summary>Regression: PruneDeletedSingersAsync runs on its own Task.Run off the broker and
    /// used to mutate _userIds with no lock while a foreground call (RefreshAsync -&gt; NotifyAsync
    /// -&gt; ResolveAsync) enumerated it, which throws "Collection was modified". Timing-based
    /// interleaving didn't reproduce this reliably (a completed-task substitute never actually
    /// yields), so this pins the race deterministically: the foreground's enumerator is left open
    /// mid-loop on a gate, and prune is given a window to mutate the same list before it resumes.
    /// Under the fix, prune's own lock acquisition simply queues behind the paused caller's, so
    /// the mutation cannot happen until the enumeration is already done.</summary>
    [Fact]
    public async Task AddUserAsync_ConcurrentWithSingerPruning_DoesNotThrowCollectionModified()
    {
        var carol = await EnqueueAsync("Carol");
        var zoeId = Guid.NewGuid();
        await _service.AddUserAsync(zoeId); // an orphan id: nobody in _userDb answers for it, so prune finds it missing

        var pausedOnce = 0;
        var pauseGate = new TaskCompletionSource();
        var resumeGate = new TaskCompletionSource();

        // Only the very first read (the foreground's, below) pauses; prune's own read must not
        // stall on the same gate or neither side ever proceeds.
        _usersRepository.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns(async callInfo =>
        {
            if (Interlocked.Exchange(ref pausedOnce, 1) == 0)
            {
                pauseGate.TrySetResult();
                await resumeGate.Task;
            }

            return ReadFromUserDb((IEnumerable<Guid>)callInfo[0]);
        });

        // ResolveAsync's read of [carol, zoe] pauses mid-resolve, still holding the lock.
        var refreshTask = _service.RefreshAsync();

        await pauseGate.Task;

        // Prune's gathering loop no longer pauses (the switch already flipped) and removes Zoe
        // from the very list the foreach above is still enumerating.
        _broker.Announce(new UsersChanged());
        await Task.Delay(50);

        resumeGate.SetResult();

        await refreshTask;

        await WaitForQueueAsync(() => _service.Users.Count == 1 && _service.Users[0].Id == carol.Id);
    }

    /// <summary>Fires on every user edit, not just deletes, so a rename must not empty the room.</summary>
    [Fact]
    public async Task UsersChanged_NobodyWasDeleted_LeavesTheQueueAlone()
    {
        await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");

        _broker.Announce(new UsersChanged());
        await _service.Reconciling;

        Assert.Equal(2, _service.Users.Count);
    }

    // Every public mutator that changes state saves and announces SingerQueueChanged exactly
    // once per call, however many internal steps it takes; one that changes nothing announces
    // nothing. AddUserAsync never touches selection (a plugin's remote sign-up must not steal the
    // host's current selection mid-show); AddAndSelectUserAsync is the console add form's one-call
    // add+select. SelectUserAsync no-ops a reselect of who's already selected.
    [Fact]
    public async Task AddUserAsync_AnnouncesExactlyOnce()
    {
        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await EnqueueAsync("Alice");

        Assert.Equal(1, announceCount);
    }

    /// <summary>Regression: a plugin offering remote sign-up adds a guest mid-show via plain
    /// AddUserAsync; it must not steal whoever the host already has selected at the console.</summary>
    [Fact]
    public async Task AddUserAsync_DoesNotChangeSelectedUser()
    {
        var alice = await EnqueueAsync("Alice");
        await _service.SelectUserAsync(alice.Id);

        var user = new KHostUser { Name = "Zoe" };
        _userDb[user.Id] = user;

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.AddUserAsync(user.Id);

        Assert.Equal(1, announceCount);
        Assert.Equal(alice.Id, _service.SelectedUserId);
    }

    /// <summary>The console's own add form: one call adds, rotates and selects the joiner, so the
    /// host who just typed the name has that singer open next — without a follow-up SelectUserAsync
    /// doubling the announce.</summary>
    [Fact]
    public async Task AddAndSelectUserAsync_SelectsTheJoiner_AndAnnouncesExactlyOnce()
    {
        var user = new KHostUser { Name = "Alice" };
        _userDb[user.Id] = user;

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.AddAndSelectUserAsync(user.Id);

        Assert.Equal(1, announceCount);
        Assert.Equal(user.Id, _service.SelectedUserId);
    }

    [Fact]
    public async Task RemoveUserAsync_AnnouncesExactlyOnce()
    {
        var alice = await EnqueueAsync("Alice");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.RemoveUserAsync(alice.Id);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task RotateQueueAsync_AnnouncesExactlyOnce_WhenSingersPresent()
    {
        var alice = await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.RotateQueueAsync(alice.Id);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task RotateQueueAsync_AnnouncesNothing_WhenQueueWasAlreadyEmpty()
    {
        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.RotateQueueAsync(Guid.NewGuid());

        Assert.Equal(0, announceCount);
    }

    [Fact]
    public async Task SelectUserAsync_AnnouncesExactlyOnce_WhenSelectionChanges()
    {
        var alice = await EnqueueAsync("Alice");
        await EnqueueAsync("Bob");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.SelectUserAsync(alice.Id);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task SelectUserAsync_AnnouncesNothing_WhenReselectingTheSameUser()
    {
        var alice = await EnqueueAsync("Alice");
        await _service.SelectUserAsync(alice.Id);

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.SelectUserAsync(alice.Id);

        Assert.Equal(0, announceCount);
    }

    [Fact]
    public async Task MoveUserUpAsync_AnnouncesExactlyOnce()
    {
        await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.MoveUserUpAsync(b.Id);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task MoveUserDownAsync_AnnouncesExactlyOnce()
    {
        var a = await EnqueueAsync("A");
        await EnqueueAsync("B");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.MoveUserDownAsync(a.Id);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task MoveUserToStartAsync_AnnouncesExactlyOnce()
    {
        await EnqueueAsync("A");
        var b = await EnqueueAsync("B");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.MoveUserToStartAsync(b.Id);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_AnnouncesExactlyOnce()
    {
        var a = await EnqueueAsync("A");
        await EnqueueAsync("B");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.MoveUserToIndexAsync(a.Id, 1);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task RefreshAsync_AnnouncesExactlyOnce()
    {
        await EnqueueAsync("A");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        await _service.RefreshAsync();

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task ReconcileSingersAsync_AnnouncesExactlyOnce_WhenASingerWasDeleted()
    {
        var bob = await EnqueueAsync("Bob");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        _userDb.Remove(bob.Id);
        _broker.Announce(new UsersChanged());

        await _service.Reconciling;
        Assert.Empty(_service.Users);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task ReconcileSingersAsync_AnnouncesNothing_WhenNothingAboutASingerMoved()
    {
        var alice = await EnqueueAsync("Alice");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        // An equal copy, as every real read returns: compared by value, or every user edit
        // anywhere redraws the queue.
        _userDb[alice.Id] = Reread(alice);
        _broker.Announce(new UsersChanged());
        await _service.Reconciling;

        Assert.Equal(0, announceCount);
    }

    /// <summary>A guest's key lands on a queued singer; the room mark reads it off Users.</summary>
    [Fact]
    public async Task ReconcileSingersAsync_AKeyAddedToAQueuedSinger_ReachesUsersAndAnnouncesOnce()
    {
        var bob = await EnqueueAsync("Bob");

        var announceCount = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announceCount++);

        _userDb[bob.Id] = Reread(bob, new KHostUserForeignKey { Source = "Example", Key = "guest-7", IsEphemeral = true });
        _broker.Announce(new UsersChanged());

        await _service.Reconciling;
        Assert.Single(_service.Users.Single().ForeignKeys);

        Assert.Equal(1, announceCount);
    }

    [Fact]
    public async Task ReconcileSingersAsync_AKeyRemovedFromAQueuedSinger_LeavesUsers()
    {
        var bob = new KHostUser { Name = "Bob" };
        bob.ForeignKeys.Add(new KHostUserForeignKey { Source = "Example", Key = "guest-7", IsEphemeral = true });
        _userDb[bob.Id] = bob;
        await _service.AddUserAsync(bob.Id);

        _userDb[bob.Id] = Reread(bob);
        _broker.Announce(new UsersChanged());

        await WaitForQueueAsync(() => _service.Users.Single().ForeignKeys.Count == 0);
    }

    // A fresh object, as a real read returns: mutating the cached one would pass without a re-read.
    private static KHostUser Reread(KHostUser user, params KHostUserForeignKey[] keys)
        => new() { Id = user.Id, Name = user.Name, Notes = user.Notes, ForeignKeys = [.. keys] };

    private static async Task WaitForQueueAsync(Func<bool> settled)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline)
        {
            if (settled())
                return;

            await Task.Delay(5);
        }

        throw new TimeoutException("The queue never settled.");
    }

    // The "moved up for a tip" mark hears only the host's own moves up, with how far they went.
    private List<SingerMovedUpByHost> HeardMovesUp()
    {
        var heard = new List<SingerMovedUpByHost>();
        _broker.Subscribe<SingerMovedUpByHost>(m => heard.Add(m));
        return heard;
    }

    [Fact]
    public async Task MoveUserUpAsync_SaysOnePlaceUp()
    {
        await EnqueueAsync("A");
        var b = await EnqueueAsync("B");
        var heard = HeardMovesUp();

        await _service.MoveUserUpAsync(b.Id);

        Assert.Equal([new SingerMovedUpByHost(b.Id, 1)], heard);
    }

    [Fact]
    public async Task MoveUserToStartAsync_SaysHowManyPlacesUp()
    {
        await EnqueueAsync("A");
        await EnqueueAsync("B");
        var c = await EnqueueAsync("C");
        var heard = HeardMovesUp();

        await _service.MoveUserToStartAsync(c.Id);

        Assert.Equal([new SingerMovedUpByHost(c.Id, 2)], heard);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_Up_SaysHowManyPlacesUp()
    {
        await EnqueueAsync("A");
        await EnqueueAsync("B");
        await EnqueueAsync("C");
        var d = await EnqueueAsync("D");
        var heard = HeardMovesUp();

        await _service.MoveUserToIndexAsync(d.Id, 1);

        Assert.Equal([new SingerMovedUpByHost(d.Id, 2)], heard);
    }

    [Fact]
    public async Task MovesThatAreNotUp_SayNothing()
    {
        var a = await EnqueueAsync("A");
        var b = await EnqueueAsync("B");
        await EnqueueAsync("C");
        var heard = HeardMovesUp();

        await _service.MoveUserDownAsync(a.Id);
        await _service.MoveUserToIndexAsync(b.Id, 2);
        await _service.MoveUserUpAsync(_service.Users[0].Id);
        await _service.MoveUserToIndexAsync(_service.Users[1].Id, 1);
        await _service.RotateQueueAsync(_service.Users[0].Id);
        await EnqueueAsync("D");

        Assert.Empty(heard);
    }

    private async Task<KHostUser> EnqueueUserOnAsync(SingerQueueService service, string name)
    {
        var user = new KHostUser { Name = name };
        _userDb[user.Id] = user;
        await service.AddUserAsync(user.Id);
        return user;
    }

    private async Task<KHostUser> EnqueueAsync(string name)
    {
        var user = new KHostUser { Name = name };
        _userDb[user.Id] = user;
        await _service.AddUserAsync(user.Id);
        return user;
    }
}
