using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Ads;
using KHost.Domain.Services.MediaPools;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Playback;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Ads;

// One line that cannot play must not cost the slot: the next line is tried until every line has had
// its turn. Runs the real pool selection (in order, and shuffled as a new playlist is) so "next" and
// "every line" mean what a host's playlist means.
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

    /// <summary>Picks as a test says, so a shuffled playlist's run of picks is fixed rather than left to chance.</summary>
    private sealed class ScriptedRandom : Random
    {
        public Func<int, int>? Rule { get; set; }

        /// <summary>Picks among more than one line; a pick from one has no choice in it.</summary>
        public int Choices { get; private set; }

        public override int Next(int maxValue)
        {
            if (maxValue > 1)
                Choices++;

            return Rule is { } rule ? rule(maxValue) : base.Next(maxValue);
        }
    }

    private readonly ScriptedRandom _random = new();
    private readonly IMediaPoolRepository _repository = Substitute.For<IMediaPoolRepository>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService, ISongLoading>();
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
        _pools = new MediaPoolService(NullLogger<MediaPoolService>.Instance, _repository, Substitute.For<IVenuesService>(), _broker, _random);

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

    /// <summary>A video whose render ran out of time (the encode's one-minute deadline) says the machine
    /// or the encoder is stuck, not that the file is bad: no other line is tried (each would wait its
    /// own minute in the same gap), the host is told as before, and the gap's slot stays due.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayNowAsync_AVideoWhoseRenderTimesOut_TriesNoOtherLine(bool wrapped)
    {
        Line(Still("Slow").Id);
        Line(Still("Good").Id);
        var timeout = new TimeoutException("No rendition after 00:01:00.");
        Exception failure = wrapped ? new KHostException("KHost couldn't prepare it.", "Check the file.", "KH-STREAM-OPEN", timeout) : timeout;
        _play = ad => ad.Visual!.Title == "Slow" ? throw failure : Task.FromResult(true);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => _service.PlayNowAsync());

        Assert.Same(failure, error);
        Assert.Equal(["Slow"], PlayedTitles());
        Assert.Empty(SkippedLogs());
    }

    [Fact]
    public async Task Gap_AVideoWhoseRenderTimesOut_EndsTheGapAndLeavesTheSlotDue()
    {
        Line(Still("Slow").Id);
        Line(Still("Good").Id);
        _play = ad => ad.Visual!.Title == "Slow"
            ? throw new KHostException("KHost couldn't prepare it.", "Check the file.", "KH-STREAM-OPEN", new TimeoutException("No rendition after 00:01:00."))
            : Task.FromResult(true);

        await _service.HandlePerformanceEndedAsync();

        Assert.Equal(["Slow"], PlayedTitles());
        Assert.Equal(1, _service.PerformancesSinceLastAd);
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

    /// <summary>Playback refuses an ad while a song loads, as it does for a loaded one.</summary>
    private void ASongLoadingUntil(Func<bool> loading)
    {
        ((ISongLoading)_playback).SongIsLoading.Returns(_ => loading());
        var ready = _play;
        _play = ad => loading() ? Task.FromResult(false) : ready(ad);
    }

    /// <summary>A press (or a gap) while a song is loading is refused before anything is chosen: in
    /// order, the next press plays the line that was due, not the one after it.</summary>
    [Fact]
    public async Task PlayNowAsync_WhileASongIsLoading_InOrder_TheNextPressPlaysTheLineThatWasDue()
    {
        Line(Still("A").Id);
        Line(Still("B").Id);
        var loading = true;
        ASongLoadingUntil(() => loading);

        Assert.False(await _service.PlayNowAsync());
        loading = false;
        Assert.True(await _service.PlayNowAsync());

        Assert.Equal(["A"], PlayedTitles());
        Assert.Empty(SkippedLogs());
    }

    /// <summary>A video line of known length saved with a zero Duration (a plugin can save one) runs
    /// to the video's own end, as playback would run it, rather than being passed over as having no length.</summary>
    [Fact]
    public async Task PlayNowAsync_AVideoLineWithAZeroDuration_PlaysForTheVideosOwnLength()
    {
        var video = Add(new Media { Id = Guid.NewGuid(), FilePath = "/media/V.mp4", Title = "V", Format = "MP4", Type = MediaType.Video, Status = MediaStatus.Ready, Duration = TimeSpan.FromSeconds(30) });
        Line(video.Id, duration: TimeSpan.Zero);
        Line(Still("Next").Id);

        Assert.True(await _service.PlayNowAsync());

        Assert.Equal(["V"], PlayedTitles());
        Assert.Empty(SkippedLogs());
        Assert.Equal(TimeSpan.FromSeconds(30), AdChannels.RunsFor(_played[0]));
    }

    /// <summary>The same line for a video whose length is unknown has nothing to run for: passed over.</summary>
    [Fact]
    public async Task PlayNowAsync_AVideoOfUnknownLengthWithAZeroDuration_IsPassedOver()
    {
        var video = Add(new Media { Id = Guid.NewGuid(), FilePath = "/media/V.mp4", Title = "V", Format = "MP4", Type = MediaType.Video, Status = MediaStatus.Ready });
        Line(video.Id, duration: TimeSpan.Zero);
        Line(Still("Next").Id);

        Assert.True(await _service.PlayNowAsync());

        Assert.Equal(["Next"], PlayedTitles());
        Assert.Contains(SkippedLogs(), m => m.Contains("no length", StringComparison.Ordinal));
    }

    // --- shuffled, as a new playlist is: the same line can come up twice running ---

    /// <summary>A new playlist's own settings (Shuffle, no-repeat 3): a press refused while a song
    /// loads leaves no line in the no-repeat window, so the line chance gives next is still free.</summary>
    [Fact]
    public async Task PlayNowAsync_WhileASongIsLoading_Shuffled_LeavesTheNoRepeatWindowAlone()
    {
        var fresh = new MediaPool { Name = "New playlist" };
        _pool.SelectionMode = fresh.SelectionMode;
        _pool.NoRepeatCount = fresh.NoRepeatCount;
        Line(Still("A").Id);
        Line(Still("B").Id);
        _random.Rule = _ => 0;   // the first line still free
        var loading = true;
        ASongLoadingUntil(() => loading);

        Assert.False(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        loading = false;
        Assert.True(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(PoolSelectionMode.Shuffle, _pool.SelectionMode);
        Assert.Equal(["A"], PlayedTitles());
    }

    /// <summary>A new playlist's own settings (Shuffle, no-repeat 3, wider than two lines): once both
    /// lines are in the window the pick is plain chance, and the Broken one can come up twice running.
    /// Every press still plays the good one.</summary>
    [Fact]
    public async Task PlayNowAsync_ShuffledWithNoRepeat_OneBrokenLineOfTwo_EveryPressPlays()
    {
        _pool.SelectionMode = PoolSelectionMode.Shuffle;
        _pool.NoRepeatCount = 3;
        Line(Still("Good").Id);
        Line(Still("Broken", MediaStatus.Broken).Id);
        _random.Rule = max => max - 1;   // always the Broken line, whenever it may be chosen

        var presses = new List<bool>();
        for (var i = 0; i < 4; i++)
            presses.Add(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal([true, true, true, true], presses);
        Assert.Equal(["Good", "Good", "Good", "Good"], PlayedTitles());
    }

    /// <summary>No no-repeat window at all: the Broken line twice running, then the good one.</summary>
    [Fact]
    public async Task PlayNowAsync_ShuffledWithoutNoRepeat_TheBrokenLineTwiceRunning_TheGoodOneStillPlays()
    {
        _pool.SelectionMode = PoolSelectionMode.Shuffle;
        _pool.NoRepeatCount = 0;
        Line(Still("Good").Id);
        Line(Still("Broken", MediaStatus.Broken).Id);
        var script = new[] { 1, 1, 0 };
        var next = 0;
        _random.Rule = _ => script[next++ % script.Length];

        var presses = new List<bool>();
        for (var i = 0; i < 3; i++)
            presses.Add(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal([true, true, true], presses);
        Assert.Equal(["Good", "Good", "Good"], PlayedTitles());
        Assert.Equal(3, SkippedLogs().Length);   // each press names the Broken line once, however often it comes up
    }

    /// <summary>Every line Broken: once each has been tried the press says no, without picking on.</summary>
    [Fact]
    public async Task PlayNowAsync_ShuffledAndEveryLineBroken_StopsOnceEachLineIsTried()
    {
        _pool.SelectionMode = PoolSelectionMode.Shuffle;
        _pool.NoRepeatCount = 3;
        Line(Still("A", MediaStatus.Broken).Id);
        Line(Still("B", MediaStatus.Broken).Id);
        _random.Rule = max => max - 1;

        Assert.False(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Empty(_played);
        Assert.Equal(2, SkippedLogs().Length);
        Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("could play", StringComparison.Ordinal));
        Assert.True(_random.Choices < 2 * AdService.PicksPerLine, $"{_random.Choices} picks for two lines");
    }

    /// <summary>A line the pick never reaches (here chance never chooses it; a weight of 0 does the
    /// same) cannot keep the press picking forever: it stops after a fixed number of picks per line
    /// and says nothing could play.</summary>
    [Fact]
    public async Task PlayNowAsync_ALineThePickNeverReaches_StopsAfterTheCap()
    {
        _pool.SelectionMode = PoolSelectionMode.Shuffle;
        _pool.NoRepeatCount = 0;
        Line(Still("Never chosen").Id);
        Line(Still("Broken", MediaStatus.Broken).Id);
        _random.Rule = max => max - 1;

        Assert.False(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Empty(_played);
        Assert.Single(SkippedLogs());
        Assert.Equal(2 * AdService.PicksPerLine, _random.Choices);
        Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("could play", StringComparison.Ordinal));
    }

    /// <summary>A nested playlist's lines count as the parent's own: two Broken lines in the child are
    /// passed over for the parent's good one, which comes up only on the third pick.</summary>
    [Fact]
    public async Task PlayNowAsync_BrokenLinesInANestedPlaylist_ThePlaylistsGoodLineStillPlays()
    {
        var child = new MediaPool { Name = "More spots", Purpose = PoolPurpose.Ads, SelectionMode = PoolSelectionMode.Sequential, NoRepeatCount = 0 };
        child.Entries.Add(new MediaPoolEntry { MediaPoolId = child.Id, Position = 0, MediaId = Still("Broken 1", MediaStatus.Broken).Id });
        child.Entries.Add(new MediaPoolEntry { MediaPoolId = child.Id, Position = 1, MediaId = Still("Broken 2", MediaStatus.Broken).Id });
        _repository.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>()).Returns(_ => Task.FromResult<IReadOnlyList<MediaPool>>([_pool, child]));
        _repository.ReadWithEntriesAsync(child.Id).Returns(_ => Task.FromResult<MediaPool?>(child));

        _pool.SelectionMode = PoolSelectionMode.Shuffle;
        _pool.NoRepeatCount = 0;
        Line(Still("Good").Id);
        _pool.Entries.Add(new MediaPoolEntry { MediaPoolId = _pool.Id, Position = 1, ChildPoolId = child.Id });
        var script = new[] { 1, 1, 0 };   // the child, the child again, then the good line
        var next = 0;
        _random.Rule = _ => script[next++ % script.Length];

        Assert.True(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["Good"], PlayedTitles());
        Assert.Equal(2, SkippedLogs().Length);
    }
}
