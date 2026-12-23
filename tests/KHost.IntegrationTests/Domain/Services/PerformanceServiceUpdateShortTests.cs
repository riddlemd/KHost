using KHost.Abstractions.Interactions;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.Domain.Services;

/// <summary>Whether a waiting turn plays its short version (Beta: short mode).</summary>
[Trait("Category", "Database")]
public class PerformanceServiceUpdateShortTests : IDisposable
{
    private readonly string _dbPath = TempSqliteFile.NewPath("khost-perf-short");
    private readonly PerformancesRepository _repository;
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly PerformanceService _service;

    public PerformanceServiceUpdateShortTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite(TempSqliteFile.ConnectionString(_dbPath))
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        var factory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<DefaultContext>>();
        using (var context = factory.CreateDbContext())
            context.Database.Migrate();

        _repository = new PerformancesRepository(factory, NullLogger<BaseRepository<Performance>>.Instance);

        _service = new PerformanceService(
            NullLogger<PerformanceService>.Instance,
            _repository,
            Substitute.For<IMediaService>(),
            Substitute.For<IUsersService>(),
            Substitute.For<IVenuesService>(),
            Substitute.For<IInteractionDispatcher>(),
            Substitute.For<IDownloadsService>(),
            Substitute.For<IServiceProvider>(),
            _broker);
    }

    public void Dispose()
    {
        try { TempSqliteFile.Delete(_dbPath); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task UpdateShortAsync_On_IsSaved()
    {
        var queued = await QueuedAsync();

        var saved = await _service.UpdateShortAsync(queued.Id, true);

        Assert.True(saved!.Short);
        Assert.True((await _repository.ReadAsync(queued.Id))!.Short);
    }

    [Fact]
    public async Task UpdateShortAsync_Off_IsSaved()
    {
        var queued = await QueuedAsync(shortVersion: true);

        await _service.UpdateShortAsync(queued.Id, false);

        Assert.False((await _repository.ReadAsync(queued.Id))!.Short);
    }

    [Fact]
    public async Task UpdateShortAsync_AnnouncesOnce_SoTheQueueRedraws()
    {
        var queued = await QueuedAsync();
        var raised = 0;
        using var subscription = _broker.Subscribe<PerformancesChanged>(_ => raised++);

        await _service.UpdateShortAsync(queued.Id, true);

        Assert.Equal(1, raised);
    }

    /// <summary>A sung turn is history: changing how it would have played means nothing.</summary>
    [Fact]
    public async Task UpdateShortAsync_ATurnNoLongerQueued_SavesNothingAndAnnouncesNothing()
    {
        var sung = await QueuedAsync(position: null);
        var raised = 0;
        using var subscription = _broker.Subscribe<PerformancesChanged>(_ => raised++);

        var result = await _service.UpdateShortAsync(sung.Id, true);

        Assert.Null(result);
        Assert.False((await _repository.ReadAsync(sung.Id))!.Short);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task UpdateShortAsync_NoSuchTurn_ReturnsNull()
        => Assert.Null(await _service.UpdateShortAsync(Guid.NewGuid(), true));

    private Task<Performance> QueuedAsync(bool shortVersion = false, int? position = 3)
        => _repository.CreateAsync(new Performance
        {
            SingerId = Guid.NewGuid(),
            MediaId = Guid.NewGuid(),
            QueuePosition = position,
            Short = shortVersion,
            CreatedDate = new DateTime(2026, 12, 4, 21, 0, 0, DateTimeKind.Utc),
        });
}
