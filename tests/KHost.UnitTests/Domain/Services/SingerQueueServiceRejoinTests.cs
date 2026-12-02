using KHost.Abstractions.Messaging.Messages;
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

/// <summary>Adding a singer who is already queued, under the real Reverse mode (which would move a joiner first).</summary>
public class SingerQueueServiceRejoinTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), $"khost-queue-rejoin-{Guid.NewGuid():N}");
    private readonly IPerformanceService _performanceService = Substitute.For<IPerformanceService>();
    private readonly IUsersRepository _usersRepository = Substitute.For<IUsersRepository>();
    private readonly IPerformancesRepository _performancesRepository = Substitute.For<IPerformancesRepository>();
    private readonly IVenuesService _venuesService = Substitute.For<IVenuesService>();
    private readonly IQueueRotationStrategyFactory _rotationFactory = Substitute.For<IQueueRotationStrategyFactory>();
    private readonly Dictionary<Guid, KHostUser> _userDb = [];
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly SingerQueueService _service;

    public SingerQueueServiceRejoinTests()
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
            _performancesRepository, _venuesService, Substitute.For<IAnalyticsService>(), _rotationFactory, Substitute.For<IShowNightClock>(), _broker);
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

    private List<Guid> Order() => [.. _service.Users.Select(u => u.Id)];

    [Fact]
    public async Task AddAndSelectUserAsync_ForAQueuedSinger_LeavesTheOrderAndSelectsThem()
    {
        var a = await EnqueueAsync("A");
        await EnqueueAsync("B");
        await EnqueueAsync("C");
        var before = Order();

        await _service.AddAndSelectUserAsync(a.Id);

        Assert.Equal(before, Order());
        Assert.Equal(a.Id, _service.SelectedUserId);
    }

    [Fact]
    public async Task AddUserAsync_ForAQueuedSinger_ChangesNothingAndAnnouncesNothing()
    {
        var a = await EnqueueAsync("A");
        await EnqueueAsync("B");
        var before = Order();

        var announced = 0;
        using var subscription = _broker.Subscribe<SingerQueueChanged>(_ => announced++);

        await _service.AddUserAsync(a.Id);

        Assert.Equal(before, Order());
        Assert.Equal(0, announced);
    }

    [Fact]
    public async Task AddUserAsync_ForAQueuedSinger_WhenTheRotationThrows_ListsThemOnce()
    {
        var a = await EnqueueAsync("A");
        var throwing = Substitute.For<IQueueRotationStrategy>();
        throwing.ApplyAsync(Arg.Any<QueueRotationContext>()).Returns<IReadOnlyList<Guid>>(_ => throw new InvalidOperationException("plugin mode"));
        _rotationFactory.Resolve(Arg.Any<QueueRotationConfig>()).Returns(throwing);

        await _service.AddUserAsync(a.Id);

        Assert.Equal([a.Id], Order());
    }
}
