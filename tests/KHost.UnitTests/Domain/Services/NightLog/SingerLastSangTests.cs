using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.NightLog;

namespace KHost.UnitTests.Domain.Services.NightLog;

/// <summary>When a singer last sang: from the night log when it has their song (when it ended), else
/// from the turn's own record (when it was queued), else never.</summary>
public class SingerLastSangTests
{
    private static readonly DateTime Night = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private readonly INightEventsRepository _events = Substitute.For<INightEventsRepository>();
    private readonly IPerformancesRepository _performances = Substitute.For<IPerformancesRepository>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly INightLog _nightLog = Substitute.For<INightLog>();
    private readonly Guid _ann = Guid.NewGuid();

    public SingerLastSangTests()
    {
        _events.ReadLastSongBySingerAsync(Arg.Any<Guid>()).Returns((NightEvent?)null);
        _performances.ReadBySingerIdAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<PerformanceFilter>(), Arg.Any<DateTime?>())
            .Returns(new PaginatedResult<Performance> { Items = [] });
    }

    private SingerLastSang Service() => new(_events, _performances, _media, _nightLog);

    private void Logged(DateTime startedAt, int played, string title = "Africa", string? artist = "Toto", Guid? venue = null)
        => _events.ReadLastSongBySingerAsync(_ann).Returns(new NightEvent
        {
            Kind = NightEventKind.SongSung, OccurredAt = startedAt, PlayedSeconds = played, SingerId = _ann,
            SongTitle = title, SongArtist = artist, VenueId = venue,
        });

    private void Sung(DateTime queuedAt, string title = "Rosanna", Guid? venue = null)
    {
        var mediaId = Guid.NewGuid();
        _performances.ReadBySingerIdAsync(_ann, 1, 1, PerformanceFilter.UnQueued, null)
            .Returns(new PaginatedResult<Performance>
            {
                Items = [new Performance { SingerId = _ann, MediaId = mediaId, CreatedDate = queuedAt, VenueId = venue }],
                TotalCount = 1,
            });
        _media.ReadAsync(mediaId).Returns(new Media { Id = mediaId, Title = title, Artist = "Toto", FilePath = "/x.mp4" });
    }

    [Fact]
    public async Task FromTheNightLog_ItIsWhenTheSongEnded()
    {
        var venue = Guid.NewGuid();
        Logged(Night, played: 240, venue: venue);

        var last = await Service().ReadAsync(_ann);

        Assert.Equal(Night.AddSeconds(240), last!.EndedAtUtc);
        Assert.Equal("Africa", last.Song);
        Assert.Equal("Toto", last.Artist);
        Assert.Equal(venue, last.VenueId);
    }

    /// <summary>A song that just ended is still in the night log's write queue: it is written first.</summary>
    [Fact]
    public async Task TheNightLog_IsFlushedBeforeItIsRead()
    {
        await Service().ReadAsync(_ann);

        Received.InOrder(() =>
        {
            _nightLog.FlushAsync();
            _events.ReadLastSongBySingerAsync(_ann);
        });
    }

    /// <summary>History from before the night log has only the turn: when it was queued.</summary>
    [Fact]
    public async Task WithNoNightLog_ItIsWhenTheirLastSungTurnWasQueued()
    {
        Sung(Night.AddDays(-30));

        var last = await Service().ReadAsync(_ann);

        Assert.Equal(Night.AddDays(-30), last!.EndedAtUtc);
        Assert.Equal("Rosanna", last.Song);
    }

    /// <summary>A turn the night log missed (one queued after its last entry) still counts.</summary>
    [Fact]
    public async Task ATurnNewerThanTheNightLogsSong_Wins()
    {
        Logged(Night, played: 200);
        Sung(Night.AddHours(2));

        Assert.Equal(Night.AddHours(2), (await Service().ReadAsync(_ann))!.EndedAtUtc);
    }

    [Fact]
    public async Task TheNightLogsSong_WinsOverAnOlderTurn()
    {
        Logged(Night, played: 200);
        Sung(Night.AddMinutes(-30));

        Assert.Equal(Night.AddSeconds(200), (await Service().ReadAsync(_ann))!.EndedAtUtc);
    }

    [Fact]
    public async Task ASingerWhoHasNeverSung_HasNoLastSang()
        => Assert.Null(await Service().ReadAsync(_ann));

    [Fact]
    public async Task AFailedRead_CountsAsNotKnown_NotAsAFirstTimer()
    {
        _events.ReadLastSongBySingerAsync(_ann).Returns<NightEvent?>(_ => throw new InvalidOperationException("db"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().ReadAsync(_ann));
    }
}
