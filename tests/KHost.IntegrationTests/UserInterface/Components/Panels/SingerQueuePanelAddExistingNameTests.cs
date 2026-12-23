using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Abstractions.Services;
using KHost.Abstractions.Services.QueueRotation;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.QueueRotation;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.UserInterface.Components.Panels;

/// <summary>Typing a name that is already taken, as the database folds names (case and accents),
/// queues that singer rather than trying to create a second one. The real repository sits behind
/// the service so the folded lookup and the folded unique index are the ones the app uses.</summary>
[Trait("Category", "Database")]
public class SingerQueuePanelAddExistingNameTests : BunitContext
{
    private const string InputSelector = "input.kh-combobox__input";
    private const string FormSelector = "form[name='add-singer-form']";

    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), $"khost-panel-add-existing-{Guid.NewGuid():N}");
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly SqliteTestDatabase _database = new();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly IUsersService _users = Substitute.For<IUsersService>();
    private readonly UsersRepository _repository;

    public SingerQueuePanelAddExistingNameTests()
    {
        _repository = new UsersRepository(_database, NullLogger<BaseRepository<KHostUser>>.Instance);

        this.AddKHostTestDefaults(broker: _broker, flash: _flash, users: _users);

        var analytics = Substitute.For<IAnalyticsService>();
        var cache = new JsonFileCacheService(NullLogger<JsonFileCacheService>.Instance, analytics, _cacheDir);

        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);
        performances.CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>())
            .Returns(new Dictionary<Guid, int>());
        performances.ReadBySingerIdAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<PerformanceFilter>(), Arg.Any<DateTime?>())
            .Returns(new PaginatedResult<Performance>());

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        _users.ReadAsync(Arg.Any<Guid>()).Returns(ci => _repository.ReadAsync((Guid)ci[0]));
        _users.FindByNameAsync(Arg.Any<string>()).Returns(ci => _repository.FindByNameAsync((string)ci[0]));
        _users.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(ci => _repository.SearchAsync((string)ci[0], (int)ci[1], (int)ci[2]));
        _users.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>(), Arg.Any<UserSearchOptions?>())
            .Returns(new PaginatedResult<KHostUser>());
        _users.CreateAsync(Arg.Any<KHostUser>()).Returns(ci => _repository.CreateAsync((KHostUser)ci[0]));

        var rotationFactory = Substitute.For<IQueueRotationStrategyFactory>();
        var strategy = Substitute.For<IQueueRotationStrategy>();
        strategy.ApplyAsync(Arg.Any<QueueRotationContext>())
            .Returns(args => Task.FromResult<IReadOnlyList<Guid>>(
                ((QueueRotationContext)args[0]).Queue.Select(u => u.Id).ToList()));
        rotationFactory.Resolve(Arg.Any<QueueRotationConfig>()).Returns(strategy);

        var usersRepository = Substitute.For<IUsersRepository>();
        usersRepository.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(args => _repository.ReadManyAsync((IEnumerable<Guid>)args[0]));
        var performancesRepository = Substitute.For<IPerformancesRepository>();
        performancesRepository.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new Dictionary<Guid, DateTime>());

        var queue = new SingerQueueService(
            NullLogger<SingerQueueService>.Instance, cache, performances, usersRepository, performancesRepository,
            venues, analytics, rotationFactory, Substitute.For<IShowNightClock>(), _broker);

        Services.AddSingleton<ISingerQueueService>(queue);
        Services.AddSingleton(venues);
        Services.AddSingleton(performances);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _database.Dispose();
            if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, recursive: true);
        }

        base.Dispose(disposing);
    }

    [Fact]
    public async Task TypingANameWithoutItsAccent_QueuesTheSingerAlreadyStored()
    {
        var jose = await _repository.CreateAsync(new KHostUser { Name = "José" });

        var cut = Render<SingerQueuePanel>();
        cut.Find(InputSelector).Input("Jose");
        await cut.Find(FormSelector).SubmitAsync();

        var queued = Assert.Single(Services.GetRequiredService<ISingerQueueService>().Users);
        Assert.Equal(jose.Id, queued.Id);
    }

    [Fact]
    public async Task ANameTakenMeanwhile_IsFlashedAndQueuesNobody()
    {
        // Nothing found by name, yet the create is refused: another path added the name first.
        _users.FindByNameAsync(Arg.Any<string>()).Returns((KHostUser?)null);
        _users.CreateAsync(Arg.Any<KHostUser>())
            .Returns<KHostUser>(_ => throw new KHostException("That name is taken.", "Pick another.", "KH-USER-NAME-TAKEN"));

        var cut = Render<SingerQueuePanel>();
        cut.Find(InputSelector).Input("Zoe");
        await cut.Find(FormSelector).SubmitAsync();

        _flash.Received(1).Show("That name is taken.", FlashType.Warning);
        Assert.Empty(Services.GetRequiredService<ISingerQueueService>().Users);
    }
}
