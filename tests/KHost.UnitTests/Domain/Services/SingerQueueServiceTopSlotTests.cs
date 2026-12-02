using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services;
using KHost.Abstractions.Services.QueueRotation;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.QueueRotation;
using KHost.Domain.Services.QueueRotation.Modes;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The top-slot lock against the rotation a join runs, under the real Reverse mode (which puts a joiner first).</summary>
public class SingerQueueServiceTopSlotTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), $"khost-queue-top-slot-{Guid.NewGuid():N}");
    private readonly IPerformanceService _performanceService = Substitute.For<IPerformanceService>();
    private readonly IUsersRepository _usersRepository = Substitute.For<IUsersRepository>();
    private readonly IPerformancesRepository _performancesRepository = Substitute.For<IPerformancesRepository>();
    private readonly IVenuesService _venuesService = Substitute.For<IVenuesService>();
    private readonly IQueueRotationStrategyFactory _rotationFactory = Substitute.For<IQueueRotationStrategyFactory>();
    private readonly Dictionary<Guid, KHostUser> _userDb = [];
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly SingerQueueService _service;

    public SingerQueueServiceTopSlotTests()
    {
        var cache = new JsonFileCacheService(NullLogger<JsonFileCacheService>.Instance, Substitute.For<IAnalyticsService>(), _cacheDir);

        _usersRepository.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(args => Task.FromResult<List<KHostUser>>([.. ((IEnumerable<Guid>)args[0]).Where(_userDb.ContainsKey).Select(id => _userDb[id])]));
        _performancesRepository.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, DateTime>());
        _performanceService.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>())
            .Returns(new Dictionary<Guid, int>());

        _rotationFactory.Resolve(Arg.Any<QueueRotationConfig>()).Returns(new ReverseStrategy());

        _service = new SingerQueueService(NullLogger<SingerQueueService>.Instance, cache, _performanceService, _usersRepository,
            _performancesRepository, _venuesService, Substitute.For<IAnalyticsService>(), _rotationFactory, _broker);
    }

    public void Dispose()
    {
        _service.Dispose();

        if (Directory.Exists(_cacheDir))
            Directory.Delete(_cacheDir, recursive: true);
    }

    private async Task<KHostUser> EnqueueAsync(string name)
    {
        var user = new KHostUser { Name = name };
        _userDb[user.Id] = user;
        await _service.AddUserAsync(user.Id);
        return user;
    }

    private async Task<KHostUser> PerformingAsync(string name)
    {
        var performer = await EnqueueAsync(name);
        await _service.MoveUserToStartAsync(performer.Id);
        _service.LockTopSlot();
        return performer;
    }

    [Fact]
    public async Task AJoinMidSong_LeavesTheSingerAtTheMicFirst()
    {
        await EnqueueAsync("B");
        var performer = await PerformingAsync("A");

        var joiner = await EnqueueAsync("Joiner");

        Assert.Equal(performer.Id, _service.Users[0].Id);
        Assert.Equal(joiner.Id, _service.Users[1].Id);
        Assert.Equal(3, _service.Users.Count);
    }

    [Fact]
    public async Task AJoinWithTheTopSlotUnlocked_RotatesTheJoinerFirst()
    {
        await EnqueueAsync("A");

        var joiner = await EnqueueAsync("Joiner");

        Assert.Equal(joiner.Id, _service.Users[0].Id);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_LeavesTheLockedSingerInPlace()
    {
        await EnqueueAsync("B");
        await EnqueueAsync("C");
        var performer = await PerformingAsync("A");

        await _service.MoveUserToIndexAsync(performer.Id, 2);

        Assert.Equal(performer.Id, _service.Users[0].Id);
    }

    [Fact]
    public async Task MoveUserToIndexAsync_RefusesANegativeIndexWhileTheTopSlotIsLocked()
    {
        var other = await EnqueueAsync("B");
        var performer = await PerformingAsync("A");

        await _service.MoveUserToIndexAsync(other.Id, -1);

        Assert.Equal(performer.Id, _service.Users[0].Id);
        Assert.Equal(other.Id, _service.Users[1].Id);
    }
}
