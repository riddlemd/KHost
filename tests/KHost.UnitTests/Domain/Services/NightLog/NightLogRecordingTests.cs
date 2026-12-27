using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.QueueRotation;
using KHost.Domain.Services.QueueRotation.Modes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.NightLog;

/// <summary>The services that write the night log, each writing what it did.</summary>
public sealed class NightLogRecordingTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), $"khost-night-log-{Guid.NewGuid():N}");
    private readonly IUsersRepository _usersRepository = Substitute.For<IUsersRepository>();
    private readonly IPerformancesRepository _performancesRepository = Substitute.For<IPerformancesRepository>();
    private readonly IPerformanceService _performanceService = Substitute.For<IPerformanceService>();
    private readonly IQueueRotationStrategyFactory _rotationFactory = Substitute.For<IQueueRotationStrategyFactory>();
    private readonly Dictionary<Guid, KHostUser> _userDb = [];
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly RecordingNightLog _log = new();
    private readonly SingerQueueService _queue;

    public NightLogRecordingTests()
    {
        var cache = new JsonFileCacheService(NullLogger<JsonFileCacheService>.Instance, Substitute.For<IAnalyticsService>(), _cacheDir);

        _usersRepository.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(args => Task.FromResult<List<KHostUser>>([.. ((IEnumerable<Guid>)args[0]).Where(_userDb.ContainsKey).Select(id => _userDb[id])]));
        _performancesRepository.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new Dictionary<Guid, DateTime>());
        _performanceService.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>()).Returns(new Dictionary<Guid, int>());
        _rotationFactory.Resolve(Arg.Any<QueueRotationConfig>()).Returns(new FifoStrategy());

        _queue = new SingerQueueService(NullLogger<SingerQueueService>.Instance, cache, _performanceService, _usersRepository,
            _performancesRepository, Substitute.For<IVenuesService>(), Substitute.For<IAnalyticsService>(), _rotationFactory,
            Substitute.For<IShowNightClock>(), _broker, _log);
    }

    public void Dispose()
    {
        _queue.Dispose();

        if (Directory.Exists(_cacheDir))
            Directory.Delete(_cacheDir, recursive: true);
    }

    private async Task<Guid> JoinAsync(string name)
    {
        var user = new KHostUser { Name = name };
        _userDb[user.Id] = user;
        await _queue.AddUserAsync(user.Id);
        return user.Id;
    }

    private IEnumerable<NightEventKind> Kinds => _log.Events.Select(e => e.Kind);

    [Fact]
    public async Task ASingerJoining_IsRecordedOnce_NotWhenAddedAgain()
    {
        var ann = await JoinAsync("Ann");
        await _queue.AddUserAsync(ann);

        var joined = Assert.Single(_log.Events);
        Assert.Equal(NightEventKind.SingerJoined, joined.Kind);
        Assert.Equal(ann, joined.SingerId);
    }

    [Fact]
    public async Task ASingerRemoved_LeavesOnce_AndOneNotQueuedLeavesNothing()
    {
        var ann = await JoinAsync("Ann");

        await _queue.RemoveUserAsync(ann);
        await _queue.RemoveUserAsync(ann);

        Assert.Equal([NightEventKind.SingerJoined, NightEventKind.SingerLeft], Kinds);
    }

    [Fact]
    public async Task TheIdleSweepsRemoval_IsRecordedAsRemovedForNoSongs()
    {
        var ann = await JoinAsync("Ann");

        using (_log.Scope(NightEventKind.SingerRemovedIdle))
            await _queue.RemoveUserAsync(ann);

        Assert.Equal(NightEventKind.SingerRemovedIdle, _log.Events[^1].Kind);
    }

    [Fact]
    public async Task MovingASingerDown_IsRecorded_AndUpComesFromTheHostsMoveMessage()
    {
        var ann = await JoinAsync("Ann");
        var ben = await JoinAsync("Ben");

        await _queue.MoveUserDownAsync(ann);
        await _queue.MoveUserToIndexAsync(ann, 0);

        var down = _log.Events.Single(e => e.Kind == NightEventKind.SingerMovedDown);
        Assert.Equal(ann, down.SingerId);
        Assert.DoesNotContain(_log.Events, e => e.Kind == NightEventKind.SingerMovedUp);
        Assert.NotEqual(ann, ben);
    }

    [Fact]
    public async Task RemoteSignups_LockingAndOpening_AreRecorded()
    {
        var signups = new RemoteSignups(_broker, NullLogger<RemoteSignups>.Instance, _log);

        await signups.SetOpenAsync(false);
        await signups.SetOpenAsync(false);
        await signups.SetOpenAsync(true);

        Assert.Equal([NightEventKind.SignupsLocked, NightEventKind.SignupsOpened], Kinds);
    }

    [Fact]
    public async Task ATipAndAMoveUpPaired_AreRecordedAsMovedUpForATip()
    {
        var ann = await JoinAsync("Ann");
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var moves = new TipMoves(_broker, _queue, new ShowNightClock(time),
            new ServiceCollection().AddSingleton(Substitute.For<IPlaybackService>()).BuildServiceProvider(), time, _log);

        moves.MovedUp(ann, 2);
        moves.Tipped(ann, 500);

        var paired = _log.Events.Single(e => e.Kind == NightEventKind.MovedUpForTip);
        Assert.Equal(2, paired.Places);
        Assert.Equal(500, paired.AmountInCents);
    }

    /// <summary>Skip writes one "Skipped" line saying what it did, not a plain move as well.</summary>
    [Fact]
    public async Task ASkip_IsRecordedAsASkip_NotAsAMoveDown()
    {
        var ann = await JoinAsync("Ann");
        await JoinAsync("Ben");
        await JoinAsync("Cy");
        var services = new ServiceCollection().AddSingleton<KHost.Domain.Services.NightLog.INightLog>(_log).BuildServiceProvider();
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Room" });
        using var skips = new SingerSkips(_broker, _queue, venues, _performanceService, Substitute.For<IShowNightClock>(),
            services, NullLogger<SingerSkips>.Instance);

        await skips.SkipTopSingerAsync();

        var skipped = _log.Events[^1];
        Assert.Equal(NightEventKind.SingerSkipped, skipped.Kind);
        Assert.Equal(ann, skipped.SingerId);
        Assert.Equal(1, skipped.Places);
        Assert.Equal("moved down 1 place", skipped.Note);
        Assert.DoesNotContain(NightEventKind.SingerMovedDown, Kinds);
    }
}
