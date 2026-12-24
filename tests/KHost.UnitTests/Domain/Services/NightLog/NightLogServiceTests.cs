using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.NightLog;

/// <summary>The real night log over an in-memory table: what it fills in, what its scopes do, and
/// the messages it writes from.</summary>
public sealed class NightLogServiceTests : IDisposable
{
    private readonly List<NightEvent> _rows = [];
    private readonly INightEventsRepository _repository = Substitute.For<INightEventsRepository>();
    private readonly IUsersRepository _users = Substitute.For<IUsersRepository>();
    private readonly IMediaRepository _media = Substitute.For<IMediaRepository>();
    private readonly IPerformancesRepository _performances = Substitute.For<IPerformancesRepository>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IShowNightClock _showNight = Substitute.For<IShowNightClock>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 23, 21, 0, 0, TimeSpan.Zero));
    private readonly Guid _venueId = Guid.NewGuid();
    private readonly NightLogService _log;

    public NightLogServiceTests()
    {
        _repository.AddAsync(Arg.Any<NightEvent>()).Returns(call =>
        {
            lock (_rows) _rows.Add(call.Arg<NightEvent>());
            return Task.CompletedTask;
        });
        _repository.ReadBetweenAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>()).Returns(call =>
        {
            var (from, to) = (call.ArgAt<DateTime>(0), call.ArgAt<DateTime>(1));
            lock (_rows) return (IReadOnlyList<NightEvent>)[.. _rows.Where(e => e.OccurredAt >= from && e.OccurredAt < to).OrderBy(e => e.OccurredAt)];
        });
        _users.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns([]);
        _media.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns([]);
        _performances.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new Dictionary<Guid, DateTime>());
        _performances.ReadQueuedAsync().Returns([]);
        _venues.SelectedVenueId.Returns(_venueId);
        _showNight.TonightStartedAtUtc().Returns(new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc));

        var services = new ServiceCollection()
            .AddSingleton(_venues)
            .AddSingleton(_showNight)
            .AddSingleton(_breakMusic)
            .BuildServiceProvider();

        _log = new NightLogService(_repository, _users, _media, _performances, _broker, _time, services,
            NullLogger<NightLogService>.Instance);
    }

    public void Dispose() => _log.Dispose();

    private async Task<List<NightEvent>> WrittenAsync()
    {
        await _log.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));
        lock (_rows) return [.. _rows];
    }

    [Fact]
    public async Task Starting_RecordsThatKHostStarted()
    {
        var written = await WrittenAsync();

        Assert.Equal(NightEventKind.AppStarted, Assert.Single(written).Kind);
    }

    [Fact]
    public async Task Record_FillsInTheTimeTheVenueTheSingerAndTheSong()
    {
        var singer = new KHostUser { Name = "Priya" };
        var media = new Media { Title = "Golden Static", Artist = "Neon Harbor", FilePath = "/s.mp4", Duration = TimeSpan.FromSeconds(232) };
        _users.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns([singer]);
        _media.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns([media]);

        _log.Record(new NightEvent { Kind = NightEventKind.SongQueued, SingerId = singer.Id, MediaId = media.Id });

        var queued = (await WrittenAsync()).Single(e => e.Kind == NightEventKind.SongQueued);
        Assert.Equal(_time.GetUtcNow().UtcDateTime, queued.OccurredAt);
        Assert.Equal(_venueId, queued.VenueId);
        Assert.Equal("Priya", queued.SingerName);
        Assert.Equal("Golden Static", queued.SongTitle);
        Assert.Equal("Neon Harbor", queued.SongArtist);
        Assert.Equal(232, queued.SongSeconds);
    }

    [Fact]
    public async Task Record_KeepsWhatTheCallerGave()
    {
        _log.Record(new NightEvent { Kind = NightEventKind.SongSung, SingerId = Guid.NewGuid(), SingerName = "DJ P", MediaId = Guid.NewGuid(), SongTitle = "Kept" });

        var sung = (await WrittenAsync()).Single(e => e.Kind == NightEventKind.SongSung);
        Assert.Equal("DJ P", sung.SingerName);
        Assert.Equal("Kept", sung.SongTitle);
        _ = _users.DidNotReceive().ReadManyAsync(Arg.Any<IEnumerable<Guid>>());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ASingerJoining_IsAFirstTimerOnlyIfTheyHaveNeverSung(bool hasSung, bool firstTime)
    {
        var singerId = Guid.NewGuid();
        _performances.ReadLastSungBySingersAsync(Arg.Any<IEnumerable<Guid>>()).Returns(hasSung
            ? new Dictionary<Guid, DateTime> { [singerId] = DateTime.UtcNow.AddDays(-7) }
            : new Dictionary<Guid, DateTime>());

        _log.Record(new NightEvent { Kind = NightEventKind.SingerJoined, SingerId = singerId });

        Assert.Equal(firstTime, (await WrittenAsync()).Single(e => e.Kind == NightEventKind.SingerJoined).FirstTime);
    }

    [Fact]
    public async Task AFailedDownload_IsPutOnWhoeverQueuedTheSong()
    {
        var singerId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        _performances.ReadQueuedAsync().Returns([new Performance { SingerId = singerId, MediaId = mediaId }]);

        _log.Record(new NightEvent { Kind = NightEventKind.DownloadFailed, MediaId = mediaId });

        Assert.Equal(singerId, (await WrittenAsync()).Single(e => e.Kind == NightEventKind.DownloadFailed).SingerId);
    }

    [Fact]
    public async Task Scope_RecordsASingerLeavingAsTheScopesKind()
    {
        using (_log.Scope(NightEventKind.SingerRemovedIdle))
            _log.Record(new NightEvent { Kind = NightEventKind.SingerLeft, SingerId = Guid.NewGuid() });

        _log.Record(new NightEvent { Kind = NightEventKind.SingerLeft, SingerId = Guid.NewGuid() });

        var kinds = (await WrittenAsync()).Select(e => e.Kind).Where(k => k != NightEventKind.AppStarted).ToList();
        Assert.Equal([NightEventKind.SingerRemovedIdle, NightEventKind.SingerLeft], kinds);
    }

    [Fact]
    public async Task Scope_WithNoKind_DropsAMoveUpAndOnlyThat()
    {
        using (_log.Scope(recordAs: null))
        {
            await _broker.PublishAsync(new SingerMovedUpByHost(Guid.NewGuid(), 2));
            _log.Record(new NightEvent { Kind = NightEventKind.SongQueued });
        }

        var kinds = (await WrittenAsync()).Select(e => e.Kind).Where(k => k != NightEventKind.AppStarted).ToList();
        Assert.Equal([NightEventKind.SongQueued], kinds);
    }

    [Fact]
    public async Task TheHostsMoveAndATip_AreRecordedFromTheirMessages()
    {
        var singerId = Guid.NewGuid();

        await _broker.PublishAsync(new SingerMovedUpByHost(singerId, 3));
        await _broker.PublishAsync(new TipEntered(singerId, 500));

        var written = await WrittenAsync();
        Assert.Equal(3, written.Single(e => e.Kind == NightEventKind.SingerMovedUp).Places);
        Assert.Equal(500, written.Single(e => e.Kind == NightEventKind.Tip).AmountInCents);
    }

    [Fact]
    public async Task BreakMusic_RecordsEachNewTrackOnce_NotAPauseOrResume()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "Warm Up", Artist = "DJ" });

        await _broker.PublishAsync(new KHost.Abstractions.Messaging.Messages.BreakMusicChanged());
        await _broker.PublishAsync(new KHost.Abstractions.Messaging.Messages.BreakMusicChanged());

        _breakMusic.State.Returns(BreakMusicState.Paused);
        await _broker.PublishAsync(new KHost.Abstractions.Messaging.Messages.BreakMusicChanged());

        _breakMusic.State.Returns(BreakMusicState.Playing);
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "Next One" });
        await _broker.PublishAsync(new KHost.Abstractions.Messaging.Messages.BreakMusicChanged());

        var tracks = (await WrittenAsync()).Where(e => e.Kind == NightEventKind.BreakMusicTrack).Select(e => e.SongTitle).ToList();
        Assert.Equal(["Warm Up", "Next One"], tracks);
    }

    [Fact]
    public async Task ReadTonight_ReadsFromTheShowNightsStart_AfterWhatIsStillBeingWritten()
    {
        _log.Record(new NightEvent { Kind = NightEventKind.SongQueued, OccurredAt = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc) });
        _log.Record(new NightEvent { Kind = NightEventKind.SignupsLocked });

        var tonight = await _log.ReadTonightAsync();

        Assert.DoesNotContain(tonight, e => e.Kind == NightEventKind.SongQueued);
        Assert.Contains(tonight, e => e.Kind == NightEventKind.SignupsLocked);
    }

    [Fact]
    public async Task AWriteThatFails_IsLoggedAndTheNextStillLands()
    {
        _repository.AddAsync(Arg.Is<NightEvent>(e => e.Kind == NightEventKind.SignupsLocked)).Returns(Task.FromException(new InvalidOperationException("disk full")));

        _log.Record(new NightEvent { Kind = NightEventKind.SignupsLocked });
        _log.Record(new NightEvent { Kind = NightEventKind.SignupsOpened });

        Assert.Contains(await WrittenAsync(), e => e.Kind == NightEventKind.SignupsOpened);
    }

    [Fact]
    public async Task AnEventWritten_IsAnnounced()
    {
        var announced = new TaskCompletionSource();
        using var _ = _broker.Subscribe<NightLogChanged>(_ => announced.TrySetResult());

        _log.Record(new NightEvent { Kind = NightEventKind.SignupsOpened });

        await announced.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
