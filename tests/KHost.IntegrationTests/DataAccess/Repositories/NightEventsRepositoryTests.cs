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

    private Task SongAsync(Guid singer, NightEventKind kind, DateTime at, int played, string title)
        => _repository.AddAsync(new NightEvent
        {
            OccurredAt = at, Kind = kind, SingerId = singer, SongTitle = title, PlayedSeconds = played,
        });

    [Fact]
    public async Task LastSong_IsTheSingersNewestSungOrStoppedSong()
    {
        var ann = Guid.NewGuid();
        await SongAsync(ann, NightEventKind.SongSung, Night, 200, "First");
        await SongAsync(ann, NightEventKind.SongStopped, Night.AddHours(1), 90, "Second");
        await SongAsync(Guid.NewGuid(), NightEventKind.SongSung, Night.AddHours(2), 200, "Someone else's");
        await _repository.AddAsync(new NightEvent { OccurredAt = Night.AddHours(3), Kind = NightEventKind.Tip, SingerId = ann });

        var last = await _repository.ReadLastSongBySingerAsync(ann);

        Assert.Equal("Second", last!.SongTitle);
        Assert.Equal(Night.AddHours(1), last.OccurredAt);
    }

    /// <summary>A song stopped before it started was never sung: it is not their last song.</summary>
    [Fact]
    public async Task LastSong_SkipsASongStoppedBeforeItStarted()
    {
        var ann = Guid.NewGuid();
        await SongAsync(ann, NightEventKind.SongSung, Night, 200, "Sung");
        await SongAsync(ann, NightEventKind.SongStopped, Night.AddHours(1), 0, "Never started");

        Assert.Equal("Sung", (await _repository.ReadLastSongBySingerAsync(ann))!.SongTitle);
    }

    [Fact]
    public async Task LastSong_ForASingerWithNone_IsNull()
        => Assert.Null(await _repository.ReadLastSongBySingerAsync(Guid.NewGuid()));
}
