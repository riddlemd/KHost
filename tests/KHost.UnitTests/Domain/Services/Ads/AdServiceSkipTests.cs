using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Ads;
using KHost.Domain.Services.MediaPools;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Ads;

// One line that cannot play must not cost the slot: the next line is tried, at most once around
// the playlist. Runs the real pool selection (in order) so "next" and "once around" mean what a
// host's playlist means.
public class AdServiceSkipTests : IDisposable
{
    private sealed class RecordingLogger : ILogger<AdService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
                Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private readonly IMediaPoolRepository _repository = Substitute.For<IMediaPoolRepository>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly RecordingLogger _logger = new();
    private readonly MediaPoolService _pools;
    private readonly AdService _service;
    private readonly MediaPool _pool = new() { Name = "Spots", Purpose = PoolPurpose.Ads, SelectionMode = PoolSelectionMode.Sequential, NoRepeatCount = 0, AdTrigger = AdTriggerMode.EveryNPerformances, AdTriggerInterval = 1 };
    private readonly List<AdPlayback> _played = [];
    private Func<AdPlayback, Task<bool>> _play;

    public AdServiceSkipTests()
    {
        _repository.ReadWithEntriesAsync(_pool.Id).Returns(_ => Task.FromResult<MediaPool?>(_pool));
        _repository.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>()).Returns(_ => Task.FromResult<IReadOnlyList<MediaPool>>([_pool]));
        _pools = new MediaPoolService(NullLogger<MediaPoolService>.Instance, _repository, Substitute.For<IVenuesService>(), _broker);

        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(new Venue { Id = Guid.NewGuid(), Name = "Bar", Settings = new Venue.VenueSettings { AdPoolId = _pool.Id } }));
        _performances.ReadQueuedAsync().Returns(_ => Task.FromResult(new List<Performance>()));
        _playback.HasConnectedScreenAsync().Returns(Task.FromResult(true));

        // What playback's own refusal does: it takes only Ready media.
        _play = ad => Task.FromResult(ad.Visual?.Status is null or MediaStatus.Ready && ad.Audio?.Status is null or MediaStatus.Ready);
        _playback.PlayAdAsync(Arg.Any<AdPlayback>()).Returns(c =>
        {
            var ad = c.Arg<AdPlayback>();
            lock (_played) _played.Add(ad);
            return _play(ad);
        });

        _service = new AdService(_logger, _playback, _pools, _media, _venues, _performances, TimeProvider.System,
            new TestOptionsMonitor<AdService.ServiceOptions>(new AdService.ServiceOptions()), _broker);
    }

    public void Dispose()
    {
        _service.Dispose();
        GC.SuppressFinalize(this);
    }

    private Media Still(string title, MediaStatus status = MediaStatus.Ready) => Add(new Media
    {
        Id = Guid.NewGuid(), FilePath = $"/media/{title}.png", Title = title, Format = "PNG", Type = MediaType.Image, Status = status,
    });

    private Media Voice(string title, TimeSpan length) => Add(new Media
    {
        Id = Guid.NewGuid(), FilePath = $"/media/{title}.mp3", Title = title, Format = "MP3", Type = MediaType.Audio, Status = MediaStatus.Ready, Duration = length,
    });

    private Media Add(Media media)
    {
        _media.ReadAsync(media.Id).Returns(Task.FromResult<Media?>(media));
        return media;
    }

    private MediaPoolEntry Line(Guid? mediaId, Guid? audioId = null, TimeSpan? audioStart = null, TimeSpan? duration = null)
    {
        var entry = new MediaPoolEntry
        {
            MediaPoolId = _pool.Id, Position = _pool.Entries.Count, MediaId = mediaId, AudioMediaId = audioId, AudioStart = audioStart, Duration = duration,
        };
        _pool.Entries.Add(entry);
        return entry;
    }

    private string[] PlayedTitles() => [.. _played.Select(ad => ad.Visual?.Title ?? ad.Audio!.Title)];

    private string[] SkippedLogs() => [.. _logger.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.Contains("skipped", StringComparison.OrdinalIgnoreCase)).Select(e => e.Message)];

    /// <summary>The audit's case: two stills in order, one Broken. Every press plays the good one.</summary>
    [Fact]
    public async Task PlayNowAsync_OneBrokenLineOfTwo_EveryPressPlays()
    {
        Line(Still("Good").Id);
        Line(Still("Broken", MediaStatus.Broken).Id);

        var presses = new List<bool>();
        for (var i = 0; i < 4; i++)
            presses.Add(await _service.PlayNowAsync());

        Assert.Equal([true, true, true, true], presses);
        Assert.Equal(["Good", "Good", "Good", "Good"], PlayedTitles());   // the Broken one never reaches playback
    }

    /// <summary>A line whose media row is gone resolves to nothing; the next line plays.</summary>
    [Fact]
    public async Task PlayNowAsync_ALineWhoseMediaIsGone_TheNextLinePlays()
    {
        Line(Guid.NewGuid());
        Line(Still("Good").Id);

        Assert.True(await _service.PlayNowAsync());
        Assert.Equal(["Good"], PlayedTitles());
        Assert.Single(SkippedLogs());
    }

    /// <summary>#16: a voiceover starting past its clip's end has nothing left to play, even when the
    /// line gives its own duration.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(8)]
    public async Task PlayNowAsync_AVoiceoverStartingPastItsEnd_TheNextLinePlays(int? seconds)
    {
        Line(Still("Card").Id, Voice("Short", TimeSpan.FromSeconds(10)).Id, audioStart: TimeSpan.FromSeconds(30),
            duration: seconds is { } s ? TimeSpan.FromSeconds(s) : null);
        Line(Still("Good").Id);

        Assert.True(await _service.PlayNowAsync());
        Assert.Equal(["Good"], PlayedTitles());
    }

    /// <summary>The file would not open (a video's encode, or a voiceover's stream): playback throws
    /// after putting itself back; the next line is tried.</summary>
    [Fact]
    public async Task PlayNowAsync_ALineWhoseStreamWillNotOpen_TheNextLinePlays()
    {
        Line(Still("Gone").Id);
        Line(Still("Good").Id);
        _play = ad => ad.Visual!.Title == "Gone"
            ? throw new KHostException("KHost couldn't prepare it.", "Check the file.", "KH-STREAM-OPEN", new FileNotFoundException("gone"))
            : Task.FromResult(true);

        Assert.True(await _service.PlayNowAsync());
        Assert.Equal(["Gone", "Good"], PlayedTitles());
    }

    [Fact]
    public async Task PlayNowAsync_AVoiceoverWhoseFileIsMissing_TheNextLinePlays()
    {
        Line(Still("Card").Id, Voice("Missing", TimeSpan.FromSeconds(10)).Id);
        Line(Still("Good").Id);
        _play = ad => ad.Audio is not null ? throw new FileNotFoundException("gone", "/media/Missing.mp3") : Task.FromResult(true);

        Assert.True(await _service.PlayNowAsync());
        Assert.Equal(["Card", "Good"], PlayedTitles());
    }

    /// <summary>Nothing plays: every line is tried once, each named once in the log, and the press
    /// says no. The gap's slot stays due.</summary>
    [Fact]
    public async Task Gap_EveryLineUnplayable_TriesEachOnceAndLeavesTheSlotDue()
    {
        Line(Still("A", MediaStatus.Broken).Id);
        Line(Guid.NewGuid());
        Line(Still("C", MediaStatus.Downloading).Id);

        await _service.HandlePerformanceEndedAsync();

        Assert.Equal(1, _service.PerformancesSinceLastAd);
        Assert.Equal(3, SkippedLogs().Length);
        Assert.Empty(_played);
        Assert.False(await _service.PlayNowAsync());
        Assert.Equal(6, SkippedLogs().Length);
    }

    /// <summary>A refusal that is not about the line (a song got loaded, the screen went) is not
    /// retried: the next line would be refused the same way and the playlist would move on for nothing.</summary>
    [Fact]
    public async Task PlayNowAsync_PlaybackRefusesForAReasonNotAboutTheLine_TriesNoOtherLine()
    {
        Line(Still("A").Id);
        Line(Still("B").Id);
        _play = _ => Task.FromResult(false);

        Assert.False(await _service.PlayNowAsync());
        Assert.Equal(["A"], PlayedTitles());
        Assert.Empty(SkippedLogs());
    }

    /// <summary>The first line's stream failed while a song was being loaded: the song wins, no
    /// second ad is tried over it.</summary>
    [Fact]
    public async Task PlayNowAsync_ASongLoadedWhileTheFirstLineFailed_TriesNoOtherLine()
    {
        Line(Still("Gone").Id);
        Line(Still("Good").Id);
        _play = _ =>
        {
            _playback.CurrentPerformance.Returns(new Performance());
            throw new FileNotFoundException("gone");
        };

        Assert.False(await _service.PlayNowAsync());
        Assert.Equal(["Gone"], PlayedTitles());
    }

    /// <summary>A failure that is not about the file (no ffmpeg, the screen's load timing out) is
    /// still told to the host as before, and no other line is tried.</summary>
    [Fact]
    public async Task PlayNowAsync_AFailureNotAboutTheLine_IsThrownAsBefore()
    {
        Line(Still("A").Id);
        Line(Still("B").Id);
        _play = _ => throw new KHostException("The screen did not load it.", "Try again.", "KH-LOAD-TIMEOUT");

        await Assert.ThrowsAsync<KHostException>(() => _service.PlayNowAsync());
        Assert.Equal(["A"], PlayedTitles());
    }
}
