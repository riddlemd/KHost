using KHost.DataAccess.Contexts;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Against a database built by the migrations, so the table is exactly what an upgrade gets.</summary>
[Trait("Category", "Database")]
public class NightEventsRepositoryTests : IDisposable
{
    private static readonly DateTime Night = new(2026, 12, 24, 2, 0, 0, DateTimeKind.Utc);

    private readonly string _dbPath = TempSqliteFile.NewPath("khost-night-log");
    private readonly NightEventsRepository _repository;

    public NightEventsRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite(TempSqliteFile.ConnectionString(_dbPath))
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        var factory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<DefaultContext>>();

        using (var context = factory.CreateDbContext())
            context.Database.Migrate();

        _repository = new NightEventsRepository(factory);
    }

    public void Dispose()
    {
        TempSqliteFile.Delete(_dbPath);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task AnEvent_ReadsBackWithEveryField()
    {
        var written = new NightEvent
        {
            OccurredAt = Night,
            Kind = NightEventKind.SongSung,
            VenueId = Guid.NewGuid(),
            SingerId = Guid.NewGuid(),
            SingerName = "Priya",
            MediaId = Guid.NewGuid(),
            SongTitle = "Golden Static",
            SongArtist = "Neon Harbor",
            PlayedSeconds = 232,
            SongSeconds = 240,
            WaitSeconds = 480,
            AmountInCents = 500,
            Places = 2,
            FirstTime = true,
            Note = "key −1",
        };

        await _repository.AddAsync(written);

        var read = Assert.Single(await _repository.ReadBetweenAsync(Night.AddHours(-1), Night.AddHours(1)));
        Assert.NotEqual(Guid.Empty, read.Id);
        Assert.Equivalent(written, read);
    }

    [Fact]
    public async Task ReadBetween_IsOneNightOldestFirst_EndExclusive()
    {
        await _repository.AddAsync(new NightEvent { OccurredAt = Night.AddMinutes(30), Kind = NightEventKind.SongQueued });
        await _repository.AddAsync(new NightEvent { OccurredAt = Night, Kind = NightEventKind.AppStarted });
        await _repository.AddAsync(new NightEvent { OccurredAt = Night.AddDays(1), Kind = NightEventKind.SignupsLocked });
        await _repository.AddAsync(new NightEvent { OccurredAt = Night.AddSeconds(-1), Kind = NightEventKind.SignupsOpened });

        var night = await _repository.ReadBetweenAsync(Night, Night.AddDays(1));

        Assert.Equal([NightEventKind.AppStarted, NightEventKind.SongQueued], night.Select(e => e.Kind));
    }
}
