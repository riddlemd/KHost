using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Ads;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Playback;
using KHost.Abstractions.Messaging.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using KHost.Common.Media;

namespace KHost.UnitTests.Domain.Services.Ads;

// One active playlist per venue, so the whole job is "is it due yet". The counters must only move
// on an ad that actually reached the screen, or a refusal silently burns the slot.
public class AdServiceTests : IDisposable
{
    /// <summary>Hand-wound: every-N-minutes is untestable against a clock that only moves forwards.</summary>
    private sealed class StoppedClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 8, 24, 20, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService, ISongLoading>();
    private readonly IMediaPoolService _pools = Substitute.For<IMediaPoolService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly StoppedClock _clock = new();
    private readonly AdService.ServiceOptions _options = new();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private bool _adPlays = true;
    private readonly AdService _service;
    private readonly AdGapForecast _forecast = new();

    private readonly Guid _poolId = Guid.NewGuid();
    private readonly Guid _venueId = Guid.NewGuid();

    public AdServiceTests()
    {
        // A flag rather than re-stubbing mid-test: NSubstitute treats a second Returns on a call
        // that has already run as a new invocation.
        _playback.PlayAdAsync(Arg.Any<AdPlayback>()).Returns(_ => Task.FromResult(_adPlays));
        _performances.ReadQueuedAsync().Returns(_ => Task.FromResult(new List<Performance>()));
        _playback.HasConnectedScreenAsync().Returns(Task.FromResult(true));

        _service = new AdService(
            NullLogger<AdService>.Instance, _playback, _pools, _media, _venues, _performances, _clock,
            new TestOptionsMonitor<AdService.ServiceOptions>(_options), _broker, _forecast);
    }

    public void Dispose()
    {
        _service.Dispose();
        GC.SuppressFinalize(this);
    }

    private MediaPool ConfigureVenue(AdTriggerMode trigger, int interval = 3, bool withPool = true)
    {
        var pool = new MediaPool { Id = _poolId, Name = "Spots", Purpose = PoolPurpose.Ads, AdTrigger = trigger, AdTriggerInterval = interval };

        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(new Venue
        {
            Id = _venueId,
            Name = "The Bar",
            Settings = new Venue.VenueSettings { AdPoolId = withPool ? _poolId : null },
        }));

        _pools.ReadWithEntriesAsync(_poolId).Returns(Task.FromResult<MediaPool?>(pool));

        var media = new Media
        {
            Id = Guid.NewGuid(),
            FilePath = "/media/spot.mp4",
            Title = "Happy Hour",
            Status = MediaStatus.Ready,
            Type = MediaType.Video,
            Duration = TimeSpan.FromSeconds(20),
        };

        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>())
            .Returns(Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = media.Id }));
        _media.ReadAsync(media.Id).Returns(Task.FromResult<Media?>(media));

        return pool;
    }

    // --- the forecast playback reads as a song starts to end ---

    /// <summary>No playlist on the venue: nothing will take the gap.</summary>
    [Fact]
    public async Task Forecast_NoAdPlaylist_SaysNoAdIsDue()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1, withPool: false);
        await _service.InitializeAsync();

        Assert.False(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));
    }

    /// <summary>Every 3rd song: asked during a song, it counts that song as sung, since the gap after
    /// it is the one being asked about.</summary>
    [Fact]
    public async Task Forecast_EveryNSongs_CountsTheEndingSongAsSung()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 3);
        await _service.InitializeAsync();

        Assert.False(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));
        await _service.HandlePerformanceEndedAsync();
        Assert.False(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));
        await _service.HandlePerformanceEndedAsync();

        Assert.True(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));
        Assert.Equal(2, _service.PerformancesSinceLastAd);
    }

    /// <summary>Asking moves nothing: the count is the gap's to move, when the song really ends.</summary>
    [Fact]
    public async Task Forecast_Asked_LeavesTheCountAndThePlaylistAlone()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);
        await _service.InitializeAsync();

        Assert.True(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));
        Assert.True(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));

        Assert.Equal(0, _service.PerformancesSinceLastAd);
        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task Forecast_EveryNMinutes_IsDueOnceTheMinutesHavePassed()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 10);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(9));
        Assert.False(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()));
    }

    /// <summary>On idle: the ending song is still queued while it plays, so it does not count as
    /// something waiting to be sung.</summary>
    [Fact]
    public async Task Forecast_OnIdle_LeavesTheEndingSongOutOfTheQueue()
    {
        ConfigureVenue(AdTriggerMode.OnIdle);
        await _service.InitializeAsync();
        var ending = new Performance { Id = Guid.NewGuid() };
        var waiting = new Performance { Id = Guid.NewGuid() };

        _performances.ReadQueuedAsync().Returns(_ => Task.FromResult(new List<Performance> { ending }));
        Assert.True(await _forecast.IsAdDueAfterAsync(ending.Id));

        _performances.ReadQueuedAsync().Returns(_ => Task.FromResult(new List<Performance> { ending, waiting }));
        Assert.False(await _forecast.IsAdDueAfterAsync(ending.Id));
    }

    /// <summary>Turning ads on mid-shift must not wait for a song to finish.</summary>
    [Fact]
    public async Task IsConfigured_AdsTurnedOnAfterStartup_PicksItUpWithoutWaitingForASongToEnd()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, withPool: false);
        await _service.InitializeAsync();

        Assert.False(_service.IsConfigured);

        ConfigureVenue(AdTriggerMode.EveryNPerformances);

        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.True(_service.IsConfigured);
    }

    [Fact]
    public async Task IsConfigured_AdsTurnedOnAfterStartup_TellsTheConsoleToRedraw()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, withPool: false);
        await _service.InitializeAsync();

        var raised = 0;
        using var subscription = _broker.Subscribe<AdsChanged>(_ => raised++);

        ConfigureVenue(AdTriggerMode.EveryNPerformances);
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task IsConfigured_AdsTurnedOffAfterStartup_LosesTheButton()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances);
        await _service.InitializeAsync();

        Assert.True(_service.IsConfigured);

        ConfigureVenue(AdTriggerMode.EveryNPerformances, withPool: false);
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.False(_service.IsConfigured);
    }

    /// <summary>Switching between two venues that both run ads is not a reason to redraw.</summary>
    [Fact]
    public async Task IsConfigured_AVenueChangeThatChangesNothing_SaysNothing()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances);
        await _service.InitializeAsync();

        var raised = 0;
        using var subscription = _broker.Subscribe<AdsChanged>(_ => raised++);

        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(0, raised);
    }

    /// <summary>A deleted playlist's id must not offer a button that cannot play.</summary>
    [Fact]
    public async Task IsConfigured_ThePlaylistTheVenueNamesIsGone_IsFalseFromStartup()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances);
        _pools.ReadWithEntriesAsync(_poolId).Returns(Task.FromResult<MediaPool?>(null));

        await _service.InitializeAsync();

        Assert.False(_service.IsConfigured);
    }

    /// <summary>A still's nominal import length must not outrank the configured default.</summary>
    [Fact]
    public async Task ComposeAsync_AStillWithNothingToHear_RunsForTheConfiguredDefault()
    {
        _options.DefaultDuration = TimeSpan.FromSeconds(10);

        var still = Library("card.png", "PNG", TimeSpan.FromSeconds(15));
        var entry = new MediaPoolEntry { MediaId = still.Id };

        var ad = await _service.ComposeAsync(entry);

        Assert.Equal(TimeSpan.FromSeconds(10), ad!.Duration);
    }

    [Fact]
    public async Task ComposeAsync_TheDefaultWasChanged_TheStillFollowsIt()
    {
        _options.DefaultDuration = TimeSpan.FromSeconds(30);

        var still = Library("card.png", "PNG", null);

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id });

        Assert.Equal(TimeSpan.FromSeconds(30), ad!.Duration);
    }

    /// <summary>App Settings says "takes effect on save": a save rewrites the overlay and reloads
    /// configuration, and the very next still must run for the new default, not the startup one.</summary>
    /// <remarks>Built through the real options wiring: mutating the object Options.Create wraps
    /// cannot tell a live read from a startup copy.</remarks>
    [Fact]
    public async Task ComposeAsync_TheDefaultIsSavedAfterStartup_TheNextStillUsesIt()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Ads:DefaultDuration"] = "00:00:10";

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddOptions<AdService.ServiceOptions>().BindConfiguration(AdService.ServiceOptions.SectionName);
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<AdService>>(NullLogger<AdService>.Instance);
        services.AddSingleton(_playback);
        services.AddSingleton(_pools);
        services.AddSingleton(_media);
        services.AddSingleton(_venues);
        services.AddSingleton(_performances);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<KHost.Abstractions.Messaging.IMessageBroker>(_broker);
        services.AddSingleton(new AdGapForecast());
        services.AddSingleton<AdService>();
        await using var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<AdService>();

        var still = Library("card.png", "PNG", null);
        Assert.Equal(TimeSpan.FromSeconds(10), (await service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id }))!.Duration);

        config["Ads:DefaultDuration"] = "00:00:30";
        config.Reload();

        Assert.Equal(TimeSpan.FromSeconds(30), (await service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id }))!.Duration);
    }

    /// <summary>A video answers for itself whatever the default says.</summary>
    [Fact]
    public async Task ComposeAsync_AVideo_RunsForItsOwnLength()
    {
        _options.DefaultDuration = TimeSpan.FromSeconds(10);

        var video = Library("spot.mp4", "MP4", TimeSpan.FromSeconds(22));

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = video.Id });

        Assert.Equal(TimeSpan.FromSeconds(22), ad!.Duration);
    }

    [Fact]
    public async Task ComposeAsync_TheEntrySaysHowLong_ThatWinsOverEverything()
    {
        _options.DefaultDuration = TimeSpan.FromSeconds(10);

        var video = Library("spot.mp4", "MP4", TimeSpan.FromSeconds(22));
        var entry = new MediaPoolEntry { MediaId = video.Id, Duration = TimeSpan.FromSeconds(7) };

        var ad = await _service.ComposeAsync(entry);

        Assert.Equal(TimeSpan.FromSeconds(7), ad!.Duration);
    }

    /// <summary>The picture and words end together; the default must not cut a voiceover.</summary>
    [Fact]
    public async Task ComposeAsync_AStillWithAVoiceover_RunsForWhatIsLeftOfTheVoiceover()
    {
        _options.DefaultDuration = TimeSpan.FromSeconds(10);

        var still = Library("card.png", "PNG", TimeSpan.FromSeconds(15));
        var voice = Library("voice.mp3", "MP3", TimeSpan.FromSeconds(25));

        var ad = await _service.ComposeAsync(new MediaPoolEntry
        {
            MediaId = still.Id,
            AudioMediaId = voice.Id,
            AudioStart = TimeSpan.FromSeconds(5),
        });

        Assert.Equal(TimeSpan.FromSeconds(20), ad!.Duration);
    }

    private async Task PerformancesAsync(int count)
    {
        for (var i = 0; i < count; i++)
            await _service.HandlePerformanceEndedAsync();
    }

    private Media Library(string title, string format, TimeSpan? duration)
    {
        var media = new Media
        {
            Id = Guid.NewGuid(),
            FilePath = $"/media/{title}",
            Title = title,
            Status = MediaStatus.Ready,
            Type = MediaType.Video,
            Format = format,
            Duration = duration,
        };

        _media.ReadAsync(media.Id).Returns(Task.FromResult<Media?>(media));
        return media;
    }

    [Fact]
    public async Task ComposeAsync_AVideoEntry_RunsForTheVideosOwnLength()
    {
        var video = Library("spot.mp4", "MP4", TimeSpan.FromSeconds(30));

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = video.Id });

        Assert.Equal(TimeSpan.FromSeconds(30), ad?.Duration);
        Assert.NotNull(ad);
        Assert.True(ad.HasOwnAudio());
    }

    // A silent card: break music keeps playing under it, which is what HasOwnAudio decides.
    [Fact]
    public async Task ComposeAsync_AStillWithNoAudio_HasNoAudioOfItsOwn()
    {
        var still = Library("card.png", "PNG", MediaFormats.DefaultImageDuration);

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id });

        Assert.NotNull(ad);
        Assert.False(ad.HasOwnAudio());

        // Its own stamped length is deliberately passed over for the configured default.
        Assert.Equal(_options.DefaultDuration, ad?.Duration);
    }

    [Fact]
    public async Task ComposeAsync_AStillWithAVoiceover_TakesTheRoom()
    {
        var still = Library("card.png", "PNG", MediaFormats.DefaultImageDuration);
        var voice = Library("voice.mp3", "MP3", TimeSpan.FromSeconds(12));

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id, AudioMediaId = voice.Id });

        Assert.NotNull(ad);
        Assert.True(ad.HasOwnAudio());
    }

    // The picture and the words should end together, so a still takes its length from the clip
    // rather than from the fifteen-second default.
    [Fact]
    public async Task ComposeAsync_AStillWithAVoiceover_RunsForTheVoiceover()
    {
        var still = Library("card.png", "PNG", MediaFormats.DefaultImageDuration);
        var voice = Library("voice.mp3", "MP3", TimeSpan.FromSeconds(12));

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id, AudioMediaId = voice.Id });

        Assert.Equal(TimeSpan.FromSeconds(12), ad?.Duration);
    }

    [Fact]
    public async Task ComposeAsync_AnAudioSegment_RunsForWhatIsLeftOfTheClip()
    {
        var voice = Library("bed.mp3", "MP3", TimeSpan.FromMinutes(5));

        var ad = await _service.ComposeAsync(new MediaPoolEntry
        {
            AudioMediaId = voice.Id,
            AudioStart = TimeSpan.FromMinutes(4),
        });

        Assert.Equal(TimeSpan.FromMinutes(1), ad?.Duration);
        Assert.Equal(TimeSpan.FromMinutes(4), ad?.AudioStart);
    }

    [Fact]
    public async Task ComposeAsync_AnExplicitDuration_WinsOverTheFiles()
    {
        var voice = Library("bed.mp3", "MP3", TimeSpan.FromMinutes(5));

        var ad = await _service.ComposeAsync(new MediaPoolEntry
        {
            AudioMediaId = voice.Id,
            AudioStart = TimeSpan.FromMinutes(1),
            Duration = TimeSpan.FromSeconds(8),
        });

        Assert.Equal(TimeSpan.FromSeconds(8), ad?.Duration);
    }

    [Fact]
    public async Task ComposeAsync_AnEntryPointingAtNothing_IsNull()
        => Assert.Null(await _service.ComposeAsync(new MediaPoolEntry()));

    /// <summary>A zero on the line is no length at all (only a plugin's save can write one): the
    /// still falls back to the default, as with no Duration.</summary>
    [Fact]
    public async Task ComposeAsync_AZeroDurationOnTheLine_CountsAsUnset()
    {
        _options.DefaultDuration = TimeSpan.FromSeconds(10);
        var still = Library("card.png", "PNG", duration: null);

        var ad = await _service.ComposeAsync(new MediaPoolEntry { MediaId = still.Id, Duration = TimeSpan.Zero });

        Assert.Equal(TimeSpan.FromSeconds(10), ad!.Duration);
    }

    [Fact]
    public async Task ComposeAsync_AVideoWithNoDuration_IsNull()
    {
        var video = Library("spot.mp4", "MP4", duration: null);

        Assert.Null(await _service.ComposeAsync(new MediaPoolEntry { MediaId = video.Id }));
    }

    // A start past the end of the clip leaves nothing to play.
    [Fact]
    public async Task ComposeAsync_AnAudioStartBeyondTheClip_IsNull()
    {
        var voice = Library("bed.mp3", "MP3", TimeSpan.FromSeconds(10));

        Assert.Null(await _service.ComposeAsync(new MediaPoolEntry
        {
            AudioMediaId = voice.Id,
            AudioStart = TimeSpan.FromSeconds(30),
        }));
    }

    [Fact]
    public async Task HostOnly_NeverFiresOnItsOwn()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);

        await PerformancesAsync(10);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task PlayNowAsync_WithHostOnly_StillPlays()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);

        Assert.True(await _service.PlayNowAsync());

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task PlayNowAsync_WithNoPlaylistChosen_PlaysNothing()
    {
        ConfigureVenue(AdTriggerMode.HostOnly, withPool: false);

        Assert.False(await _service.PlayNowAsync());

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNPerformances_DoesNotFireEarly()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 3);

        await PerformancesAsync(2);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNPerformances_FiresOnTheNth()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 3);

        await PerformancesAsync(3);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNPerformances_ResetsAndFiresAgainOnTheNextRun()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 2);

        await PerformancesAsync(4);

        await _playback.Received(2).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    // A zero interval reads the same either way here: the counter is already 1 by the time it
    // is compared. The clamp that matters is on the minutes trigger below.
    [Fact]
    public async Task EveryNPerformances_WithAZeroInterval_FiresEveryGap()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 0);

        await PerformancesAsync(2);

        await _playback.Received(2).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    // The clock starts at initialization, so the first ad waits its interval rather than firing
    // into the first gap of the night.
    [Fact]
    public async Task EveryNMinutes_DoesNotFireBeforeTheIntervalHasPassed()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 20);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(19));
        await PerformancesAsync(5);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNMinutes_FiresAtTheNextGapAfterTheInterval()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 20);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(21));
        await PerformancesAsync(1);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNMinutes_NeverPlayedYet_IsDueAtTheFirstGap()
    {
        // Startup calls InitializeAsync so the clock is normally already stamped; this is the
        // fallback if that ordering ever changes: treat "never played" as due, not null.
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 20);

        Assert.Null(_service.LastAdAtUtc);

        await PerformancesAsync(1);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNMinutes_FiresOnTheIntervalItself()
    {
        // Exactly the interval, not a minute past it: every other test clears the boundary by a
        // margin, which leaves > and >= indistinguishable and an off-by-one free to ship.
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 20);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(20));
        await PerformancesAsync(1);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNMinutes_AnInstantBeforeTheInterval_DoesNotFire()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 20);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(20) - TimeSpan.FromTicks(1));
        await PerformancesAsync(1);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNMinutes_DoesNotFireTwiceInTheSameWindow()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 20);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(21));
        await PerformancesAsync(3);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    // Unclamped, TimeSpan.FromMinutes(0) is always elapsed, so a hand-edited zero would put an
    // ad in every single gap all night.
    [Fact]
    public async Task EveryNMinutes_WithAZeroInterval_StillWaitsAMinute()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 0);
        await _service.InitializeAsync();

        await PerformancesAsync(3);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task EveryNMinutes_WithAZeroInterval_FiresOnceTheClampedMinuteHasPassed()
    {
        ConfigureVenue(AdTriggerMode.EveryNMinutes, interval: 0);
        await _service.InitializeAsync();

        _clock.Advance(TimeSpan.FromMinutes(2));
        await PerformancesAsync(1);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task OnIdle_WithASongStillQueued_DoesNotFire()
    {
        ConfigureVenue(AdTriggerMode.OnIdle);
        _performances.ReadQueuedAsync().Returns(_ => Task.FromResult(new List<Performance> { new() }));

        await PerformancesAsync(1);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    // The singer whose last song just ended is still in the queue with nothing left to sing, which
    // is the usual shape of "nobody is queued" in the gap after a song.
    [Fact]
    public async Task OnIdle_NoSongsQueued_Fires()
    {
        ConfigureVenue(AdTriggerMode.OnIdle);

        await PerformancesAsync(1);

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    // Choosing moves the playlist on, so a refusal after choosing would skip an ad in order.
    [Fact]
    public async Task PlayNowAsync_OverALoadedSong_RefusesWithoutChoosing()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);
        _playback.CurrentPerformance.Returns(new Performance());

        Assert.False(await _service.PlayNowAsync());

        await _pools.DidNotReceive().SelectNextAsync(Arg.Any<Guid>(), Arg.Any<Guid?>());
    }

    // Playback refuses an ad for the whole of a song's load, before CurrentPerformance is set.
    [Fact]
    public async Task PlayNowAsync_WhileASongIsLoading_RefusesWithoutChoosing()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);
        ((ISongLoading)_playback).SongIsLoading.Returns(true);

        Assert.False(await _service.PlayNowAsync());

        await _pools.DidNotReceive().SelectNextAsync(Arg.Any<Guid>(), Arg.Any<Guid?>());
        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task PlayNowAsync_WithNoScreen_RefusesWithoutChoosing()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);
        _playback.HasConnectedScreenAsync().Returns(Task.FromResult(false));

        Assert.False(await _service.PlayNowAsync());

        await _pools.DidNotReceive().SelectNextAsync(Arg.Any<Guid>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task PlayNowAsync_IdleWithAScreen_ChoosesAndPlays()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);

        Assert.True(await _service.PlayNowAsync());

        await _pools.Received(1).SelectNextAsync(_poolId, Arg.Any<Guid?>());
    }

    // Deleting the venue's playlist left the console offering an ad it could only refuse.
    [Fact]
    public async Task IsConfigured_TheVenuesPlaylistIsDeleted_LosesTheButton()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);
        await _service.InitializeAsync();
        Assert.True(_service.IsConfigured);

        _pools.ReadWithEntriesAsync(_poolId).Returns(Task.FromResult<MediaPool?>(null));
        await _broker.PublishAsync(new MediaPoolsChanged());

        Assert.False(_service.IsConfigured);
    }

    // A refusal leaves the slot due, so the next gap tries again rather than skipping it.
    [Fact]
    public async Task ARefusedAd_LeavesTheCounterDue()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 2);
        _adPlays = false;

        await PerformancesAsync(2);
        Assert.Equal(2, _service.PerformancesSinceLastAd);

        _adPlays = true;
        await PerformancesAsync(1);

        // Two attempts, not three: the refusal left the slot due, so the very next gap retried it
        // rather than waiting another full interval.
        await _playback.Received(2).PlayAdAsync(Arg.Any<AdPlayback>());
        Assert.Equal(0, _service.PerformancesSinceLastAd);
    }

    [Fact]
    public async Task AnEmptyPlaylist_PlaysNothingAndLeavesTheCounterDue()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);
        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>()).Returns(Task.FromResult<MediaPoolEntry?>(null));

        await PerformancesAsync(1);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
        Assert.Equal(1, _service.PerformancesSinceLastAd);
    }

    [Fact]
    public async Task AFailingPlaylistRead_DoesNotThrowIntoTheQueue()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);
        _pools.ReadWithEntriesAsync(_poolId).Returns<Task<MediaPool?>>(_ => throw new InvalidOperationException("boom"));

        // The exception must stop here: it is raised inside the gap after a performance, and the
        // next singer is waiting on that gap finishing.
        await PerformancesAsync(1);

        await _playback.DidNotReceive().PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task AnAdPlaying_AnnouncesAdsChanged()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);

        var raised = 0;
        using var subscription = _broker.Subscribe<AdsChanged>(_ => raised++);

        await PerformancesAsync(1);

        Assert.True(raised > 0);
    }

    [Fact]
    public async Task PerformanceEndedOnPlayback_ReachesTheService()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);

        var gap = new PerformanceEndedEventArgs();
        _playback.PerformanceEnded += Raise.EventWith(gap);
        await gap.WhenFilledAsync();

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    // Playback holds break music down until the gap's work finishes, so an ad that registered
    // nothing would start underneath a bed that had already come back.
    [Fact]
    public async Task PerformanceEnded_RegistersItsWorkOnTheGap()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);

        var gap = new PerformanceEndedEventArgs();
        _playback.PerformanceEnded += Raise.EventWith(gap);

        await gap.WhenFilledAsync();

        await _playback.Received(1).PlayAdAsync(Arg.Any<AdPlayback>());
    }

    [Fact]
    public async Task PerformanceEnded_TheGapWaitsForTheAdToStart()
    {
        // WhenFilledAsync completes immediately when nothing registered, so asserting play after
        // awaiting it would pass either way; holding PlayAdAsync open is what tells them apart.
        var started = new TaskCompletionSource();
        var finish = new TaskCompletionSource<bool>();

        _playback.PlayAdAsync(Arg.Any<AdPlayback>()).Returns(_ =>
        {
            started.TrySetResult();
            return finish.Task;
        });

        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);

        var gap = new PerformanceEndedEventArgs();
        _playback.PerformanceEnded += Raise.EventWith(gap);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var filled = gap.WhenFilledAsync();

        Assert.False(filled.IsCompleted, "the gap released before the ad had started");

        finish.SetResult(true);

        await filled.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // --- an ad starting must never hold up playback calling back in (audit ads #2 case c) ---

    /// <summary>Playback can end a song while the ad is starting (a load slipped in and the ad then
    /// failed): it raises PerformanceEnded and waits for the gap to be filled before PlayAdAsync
    /// returns. The gap's handler must not wait for the ad that is waiting for it.</summary>
    [Fact]
    public async Task PlayNowAsync_PlaybackEndsASongWhileTheAdStarts_NeitherWaitsForTheOther()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 1);
        var calls = 0;
        _playback.PlayAdAsync(Arg.Any<AdPlayback>()).Returns(async _ =>
        {
            if (Interlocked.Increment(ref calls) > 1)
                return true;

            // What EndedAsync does: raise the event, then await whatever the gap registered.
            var gap = new PerformanceEndedEventArgs();
            _playback.PerformanceEnded += Raise.EventWith(gap);
            await gap.WhenFilledAsync();
            return false;
        });

        var pressed = _service.PlayNowAsync();

        Assert.False(await pressed.WaitAsync(TimeSpan.FromSeconds(5)));

        // The song still counted, and the slot is still due: the ad starting failed.
        Assert.Equal(1, _service.PerformancesSinceLastAd);

        // And the button works afterwards.
        Assert.True(await _service.PlayNowAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, _service.PerformancesSinceLastAd);
    }

    /// <summary>The crossfade forecast is asked by playback, which may be inside the ad's start.</summary>
    [Fact]
    public async Task Forecast_AskedWhileAnAdIsStarting_AnswersWithoutWaitingForIt()
    {
        ConfigureVenue(AdTriggerMode.EveryNPerformances, interval: 3);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _playback.PlayAdAsync(Arg.Any<AdPlayback>()).Returns(_ =>
        {
            started.TrySetResult();
            return finish.Task;
        });

        var pressed = _service.PlayNowAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(await _forecast.IsAdDueAfterAsync(Guid.NewGuid()).WaitAsync(TimeSpan.FromSeconds(5)));

        finish.SetResult(true);
        Assert.True(await pressed.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Two presses at once take turns: the second picks only after the first ad has
    /// started, so the playlist moves on once per ad and the counters reset once per ad.</summary>
    [Fact]
    public async Task PlayNowAsync_TwoPressesAtOnce_TakeTurnsOverThePick()
    {
        ConfigureVenue(AdTriggerMode.HostOnly);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _playback.PlayAdAsync(Arg.Any<AdPlayback>()).Returns(_ =>
        {
            if (Interlocked.Increment(ref calls) > 1)
                return Task.FromResult(true);

            started.TrySetResult();
            return finish.Task;
        });

        var first = _service.PlayNowAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Not waited for: a press that did not wait its turn would pick, and finish, before PlayNowAsync
        // returned, since everything it calls here answers at once.
        var second = _service.PlayNowAsync();

        Assert.False(second.IsCompleted);
        await _pools.Received(1).SelectNextAsync(_poolId, Arg.Any<Guid?>());

        finish.SetResult(true);
        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await second.WaitAsync(TimeSpan.FromSeconds(5)));
        await _pools.Received(2).SelectNextAsync(_poolId, Arg.Any<Guid?>());
    }
}
