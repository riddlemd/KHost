using System.Security.Cryptography;
using System.Text.Json;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.ShortMode;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.ShortMode;

/// <summary>Plans worked out in the background, kept one file per song, and switched by the host.
/// The song is made up: bars every second for 100 s, words until 19 s and again from 60 s, and a
/// backing track that is the same tone with the same clicks in every bar, so every bar matches.</summary>
public sealed class ShortModePlansTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-short-plans-{Guid.NewGuid():N}");
    private readonly string _stem;
    private readonly TestOptionsMonitor<ShortModePlans.ServiceOptions> _options = new(new() { ShortMode = true });
    private readonly ISongTiming _timedLyrics = Substitute.For<ISongTiming>();
    private readonly IMediaRendererService _renderers = Substitute.For<IMediaRendererService>();
    private readonly IStemStreamService _stems = Substitute.For<IStemStreamService>();
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private readonly IBackingTrackDecoder _decoder = Substitute.For<IBackingTrackDecoder>();
    private readonly IHttpClientFactory _http = Substitute.For<IHttpClientFactory>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Media _media;

    private static readonly double[] Bars = [.. Enumerable.Range(0, 101).Select(i => (double)i)];

    public ShortModePlansTests()
    {
        Directory.CreateDirectory(_directory);
        _stem = Path.Combine(_directory, "ins.ogg");
        File.WriteAllBytes(_stem, [1, 2, 3]);

        var song = Path.Combine(_directory, "song.kit");
        File.WriteAllBytes(song, [0]);
        _media = new Media { Id = Guid.NewGuid(), FilePath = song, Title = "War Pigs" };

        _timedLyrics.GetTimingAsWrittenAsync(song, Arg.Any<CancellationToken>()).Returns(Lyrics(Bars));
        _renderers.RenderAsync(Arg.Any<MediaRenderRequest>(), Arg.Any<CancellationToken>()).Returns(Rendition());
        _stems.ResolveStemInput("http://host/media/s1/ins.ogg").Returns(_stem);
        _decoder.DecodeAsync(_stem, Arg.Any<CancellationToken>()).Returns(LikeBars(100));
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private MediaRendition Rendition() => new()
    {
        Stems = [new StemSource(1, AudioTrackRole.Music, "http://host/media/s1/ins.ogg", 100)],
        Session = new MediaStreamSession { Id = "s1", SourcePath = _media.FilePath, StartOffset = TimeSpan.Zero, Pitch = 0, Tempo = 0 },
    };

    private ShortModePlans Plans() => new(
        NullLogger<ShortModePlans>.Instance, _options, _timedLyrics, _renderers, _stems, _streams, _decoder, _http, _broker, _directory);

    private async Task<ShortModePlans> WorkedOutAsync(ShortModePlans? plans = null)
    {
        plans ??= Plans();
        var done = new TaskCompletionSource();
        using var subscription = _broker.Subscribe<ShortPlansChanged>(_ =>
        {
            if (plans.StatusOf(_media.Id) != ShortPlanStatus.Working) done.TrySetResult();
        });

        plans.Request(_media);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return plans;
    }

    [Fact]
    public async Task Request_WorksOutTheSongAndKeepsIt()
    {
        var plans = await WorkedOutAsync();

        Assert.Equal(ShortPlanStatus.Ready, plans.StatusOf(_media.Id));
        var plan = plans.Read(_media.Id)!;

        // Stretch 19–60: keep two bars after (21), four before the next word (56).
        var cut = Assert.Single(plan.Cuts);
        Assert.Equal((21.0, 56.0), (cut.From, cut.To));
        Assert.Equal(100, plan.DurationSeconds);
        Assert.True(File.Exists(Path.Combine(_directory, $"{_media.Id:N}.json")));
    }

    [Fact]
    public async Task Request_KeepsItAcrossARestart()
    {
        await WorkedOutAsync();

        var cut = Assert.Single(Plans().Read(_media.Id)!.Cuts);
        Assert.Equal((21.0, 56.0), (cut.From, cut.To));
    }

    [Fact]
    public async Task Request_ClosesTheSessionTheStemsCameIn()
    {
        await WorkedOutAsync();

        await _streams.Received(1).CloseAsync("s1");
    }

    [Fact]
    public async Task Request_AsksForTheStemsAsAScreenThatMixesThem()
    {
        await WorkedOutAsync();

        await _renderers.Received(1).RenderAsync(Arg.Is<MediaRenderRequest>(r => r.Target.MixesStems && r.Pitch == 0 && r.Tempo == 0), Arg.Any<CancellationToken>());
    }

    /// <summary>The same rules and the same backing track: nothing to listen to again.</summary>
    /// <summary>Files kept by earlier builds still read: a field no longer kept is passed over.</summary>
    [Fact]
    public void Read_AFileWithTheStretchesLeftInFull_StillReads()
    {
        File.WriteAllText(Path.Combine(_directory, $"{_media.Id:N}.json"), $$"""
            { "rulesVersion": {{ShortModeRules.Version}}, "audioHash": "x", "durationSeconds": 100,
              "cuts": [ { "from": 21, "to": 56, "match": 0.9, "loudnessDb": 0, "on": true } ],
              "leftInFull": [ { "from": 70, "to": 95 } ] }
            """);

        var cut = Assert.Single(Plans().Read(_media.Id)!.Cuts);
        Assert.Equal((21.0, 56.0), (cut.From, cut.To));
    }

    [Fact]
    public async Task Request_ACurrentPlan_IsNotWorkedOutAgain()
    {
        await WorkedOutAsync();
        await WorkedOutAsync(Plans());

        await _decoder.Received(1).DecodeAsync(_stem, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Request_ADifferentBackingTrack_IsWorkedOutAgain_KeepingTheHostsOffSwitches()
    {
        var plans = await WorkedOutAsync();
        await plans.SetCutAsync(_media.Id, 0, false);

        File.WriteAllBytes(_stem, [9, 9, 9]);
        await WorkedOutAsync(Plans());

        await _decoder.Received(2).DecodeAsync(_stem, Arg.Any<CancellationToken>());
        Assert.False(Assert.Single(Plans().Read(_media.Id)!.Cuts).On);
    }

    /// <summary>A rules bump: the kept plan is not used, so every caller asks for a new one, and the
    /// new one keeps the host's off switches.</summary>
    [Fact]
    public async Task Read_APlanFromOlderRules_IsWorkedOutAgain_KeepingTheHostsOffSwitches()
    {
        var plans = await WorkedOutAsync();
        await plans.SetCutAsync(_media.Id, 0, false);
        var stale = plans.Read(_media.Id)! with { RulesVersion = ShortModeRules.Version - 1 };
        File.WriteAllText(Path.Combine(_directory, $"{_media.Id:N}.json"), JsonSerializer.Serialize(stale, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        var afterRestart = Plans();

        Assert.Null(afterRestart.Read(_media.Id));
        Assert.NotEqual(ShortPlanStatus.Ready, afterRestart.StatusOf(_media.Id));
        Assert.Null(afterRestart.TimelineFor(new Performance { MediaId = _media.Id, Short = true }));

        await WorkedOutAsync(afterRestart);

        await _decoder.Received(2).DecodeAsync(_stem, Arg.Any<CancellationToken>());
        var replanned = afterRestart.Read(_media.Id)!;
        Assert.Equal(ShortModeRules.Version, replanned.RulesVersion);
        Assert.False(Assert.Single(replanned.Cuts).On);
    }

    /// <summary>A song that came back with a different backing track: the kept plan is not played.</summary>
    [Fact]
    public async Task ReadFor_ADifferentBackingTrack_IsNull()
    {
        var plans = await WorkedOutAsync();
        File.WriteAllBytes(_stem, [9, 9, 9]);

        Assert.Null(await plans.ReadForAsync(_media, MusicStem));
    }

    [Fact]
    public async Task ReadFor_TheBackingTrackItWasWorkedOutFrom_IsThePlan()
    {
        var plans = await WorkedOutAsync();

        Assert.Same(plans.Read(_media.Id), await plans.ReadForAsync(_media, MusicStem));
    }

    [Fact]
    public async Task ReadFor_NoPlanYet_IsNull()
        => Assert.Null(await Plans().ReadForAsync(_media, MusicStem));

    private static readonly StemSource[] MusicStem = [new StemSource(1, AudioTrackRole.Music, "http://host/media/s1/ins.ogg", 100)];

    /// <summary>The lyrics offset moves the words for a lagging display; the cuts belong to the
    /// audio, so they are worked out from the words where the song has them.</summary>
    [Fact]
    public async Task Request_WithALyricsOffset_CutsWhereTheSongHasItsWords()
    {
        var provider = Substitute.For<ITimedLyricsProvider>();
        provider.CanProvide(_media.FilePath).Returns(true);
        provider.GetTimedLyricsAsync(_media.FilePath, Arg.Any<CancellationToken>()).Returns(Lyrics(Bars));
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar", Settings = new Venue.VenueSettings { LyricsOffsetMilliseconds = -2000 } });
        using var timing = new TimedLyricsService(
            NullLogger<TimedLyricsService>.Instance, [provider],
            new TestOptionsMonitor<PlaybackService.ServiceOptions>(new()), _broker, venues: venues);
        var plans = new ShortModePlans(
            NullLogger<ShortModePlans>.Instance, _options, timing, _renderers, _stems, _streams, _decoder, _http, _broker, _directory);

        await WorkedOutAsync(plans);

        var cut = Assert.Single(plans.Read(_media.Id)!.Cuts);
        Assert.Equal((21.0, 56.0), (cut.From, cut.To));
    }

    /// <summary>A provider having a bad moment is not a song without bars: asked again next time.</summary>
    [Fact]
    public async Task IsOffered_AfterTheProviderFailedOnce_AsksAgain()
    {
        var provider = Substitute.For<ITimedLyricsProvider>();
        provider.CanProvide(_media.FilePath).Returns(true);
        provider.GetTimedLyricsAsync(_media.FilePath, Arg.Any<CancellationToken>())
            .Returns(_ => throw new IOException("busy"), _ => Task.FromResult<TimedLyrics?>(Lyrics(Bars)));
        using var timing = new TimedLyricsService(
            NullLogger<TimedLyricsService>.Instance, [provider],
            new TestOptionsMonitor<PlaybackService.ServiceOptions>(new()), _broker);
        var plans = new ShortModePlans(
            NullLogger<ShortModePlans>.Instance, _options, timing, _renderers, _stems, _streams, _decoder, _http, _broker, _directory);

        Assert.False(await plans.IsOfferedAsync(_media));
        Assert.NotEqual(ShortPlanStatus.NotOffered, plans.StatusOf(_media.Id));
        Assert.True(await plans.IsOfferedAsync(_media));
    }

    /// <summary>A renderer that serves its stems itself, over http: read from there.</summary>
    [Fact]
    public async Task Request_ABackingTrackServedOverHttp_IsWorkedOut()
    {
        const string url = "http://plugin/stems/ins.ogg";
        _renderers.RenderAsync(Arg.Any<MediaRenderRequest>(), Arg.Any<CancellationToken>()).Returns(new MediaRendition
        {
            Stems = [new StemSource(1, AudioTrackRole.Music, url, 100)],
        });
        _stems.ResolveStemInput(url).Returns(url);
        _http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Serving([1, 2, 3])));
        _decoder.DecodeAsync(url, Arg.Any<CancellationToken>()).Returns(LikeBars(100));

        var plans = await WorkedOutAsync();

        Assert.Equal(ShortPlanStatus.Ready, plans.StatusOf(_media.Id));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData([1, 2, 3])), plans.Read(_media.Id)!.AudioHash);
    }

    private sealed class Serving(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    /// <summary>A renderer that never answers costs that song only: it fails at the deadline, and
    /// the next song waiting is worked out.</summary>
    [Fact]
    public async Task Request_ARendererThatNeverAnswers_FailsAtTheDeadline_AndFreesTheWorkForTheNextSong()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-05T20:00:00Z"));
        var hung = new TaskCompletionSource<MediaRendition>();
        var answer = Rendition();
        _renderers.RenderAsync(Arg.Any<MediaRenderRequest>(), Arg.Any<CancellationToken>()).Returns(hung.Task, Task.FromResult(answer));
        var plans = new ShortModePlans(
            NullLogger<ShortModePlans>.Instance, _options, _timedLyrics, _renderers, _stems, _streams, _decoder, _http, _broker, _directory, clock);
        var other = new Media { Id = Guid.NewGuid(), FilePath = _media.FilePath, Title = "Tom Sawyer" };
        var otherDone = new TaskCompletionSource();
        using var subscription = _broker.Subscribe<ShortPlansChanged>(changed =>
        {
            if (changed.MediaId == other.Id && plans.StatusOf(other.Id) != ShortPlanStatus.Working) otherDone.TrySetResult();
        });

        plans.Request(_media);
        // The second song is asked for only once the first holds the work: both requests start
        // their own task, and either could otherwise take the work (and the hung renderer) first.
        for (var i = 0; i < 500 && !_renderers.ReceivedCalls().Any(); i++) await Task.Delay(10);
        plans.Request(other);
        clock.Advance(ShortModePlans.WorkDeadline);
        await otherDone.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ShortPlanStatus.Failed, plans.StatusOf(_media.Id));
        Assert.Equal(ShortPlanStatus.Ready, plans.StatusOf(other.Id));
        await _renderers.Received(1).RenderAsync(Arg.Any<MediaRenderRequest>(), Arg.Is<CancellationToken>(t => t.CanBeCanceled && t.IsCancellationRequested));
    }

    [Fact]
    public async Task Request_AFailure_PlaysInFullAndStillClosesTheSession()
    {
        _decoder.DecodeAsync(_stem, Arg.Any<CancellationToken>()).Returns<float[]>(_ => throw new InvalidOperationException("no ffmpeg"));

        var plans = await WorkedOutAsync();

        Assert.Equal(ShortPlanStatus.Failed, plans.StatusOf(_media.Id));
        Assert.Null(plans.Read(_media.Id));
        await _streams.Received(1).CloseAsync("s1");
    }

    [Fact]
    public async Task Request_ASongWithoutBars_IsNotOffered()
    {
        _timedLyrics.GetTimingAsWrittenAsync(_media.FilePath, Arg.Any<CancellationToken>()).Returns(Lyrics([]));

        var plans = await WorkedOutAsync();

        Assert.Equal(ShortPlanStatus.NotOffered, plans.StatusOf(_media.Id));
        Assert.False(await plans.IsOfferedAsync(_media));
        await _renderers.DidNotReceive().RenderAsync(Arg.Any<MediaRenderRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IsOffered_ASongWithBars_IsTrue()
        => Assert.True(await Plans().IsOfferedAsync(_media));

    [Fact]
    public async Task IsOffered_ShortModeOff_IsFalse()
    {
        _options.Set(new() { ShortMode = false });

        Assert.False(await Plans().IsOfferedAsync(_media));
    }

    [Fact]
    public void Request_ShortModeOff_DoesNothing()
    {
        _options.Set(new() { ShortMode = false });
        var plans = Plans();

        plans.Request(_media);

        Assert.Equal(ShortPlanStatus.Unknown, plans.StatusOf(_media.Id));
    }

    [Fact]
    public async Task SetCut_IsKeptInTheSongsFile()
    {
        var plans = await WorkedOutAsync();
        var announced = 0;
        using var subscription = _broker.Subscribe<ShortPlansChanged>(_ => announced++);

        await plans.SetCutAsync(_media.Id, 0, false);

        Assert.False(Assert.Single(Plans().Read(_media.Id)!.Cuts).On);
        Assert.Equal(1, announced);
    }

    /// <summary>A disk that refuses the write costs the file, not the switch: it holds for tonight,
    /// and no half-written file is left behind.</summary>
    [Fact]
    public async Task SetCut_AFileThatCannotBeWritten_StillSwitchesForTonight()
    {
        var plans = await WorkedOutAsync();
        var path = Path.Combine(_directory, $"{_media.Id:N}.json");
        File.Delete(path);
        Directory.CreateDirectory(path);   // where the file goes, so the move over it fails

        var changed = await plans.SetCutAsync(_media.Id, 0, false);

        Assert.False(Assert.Single(changed!.Cuts).On);
        Assert.False(Assert.Single(plans.Read(_media.Id)!.Cuts).On);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task SetCut_NoSuchCut_IsNull()
        => Assert.Null(await (await WorkedOutAsync()).SetCutAsync(_media.Id, 5, false));

    [Fact]
    public async Task Reset_TurnsEverythingBackOn()
    {
        var plans = await WorkedOutAsync();
        await plans.SetCutAsync(_media.Id, 0, false);

        var reset = await plans.ResetAsync(_media.Id);

        Assert.True(Assert.Single(reset!.Cuts).On);
    }

    [Fact]
    public async Task TimelineFor_AShortTurn_IsTheShortVersion()
    {
        var plans = await WorkedOutAsync();

        var timeline = plans.TimelineFor(new Performance { MediaId = _media.Id, Short = true });

        Assert.Equal(65, timeline!.Length, 6);
    }

    [Fact]
    public async Task TimelineFor_ATurnNotMarkedShort_IsNull()
        => Assert.Null((await WorkedOutAsync()).TimelineFor(new Performance { MediaId = _media.Id }));

    [Fact]
    public async Task TimelineFor_EveryCutSwitchedOff_IsNull()
    {
        var plans = await WorkedOutAsync();
        await plans.SetCutAsync(_media.Id, 0, false);

        Assert.Null(plans.TimelineFor(new Performance { MediaId = _media.Id, Short = true }));
    }

    [Fact]
    public async Task TimelineFor_ShortModeTurnedOff_IsNull()
    {
        var plans = await WorkedOutAsync();
        _options.Set(new() { ShortMode = false });

        Assert.Null(plans.TimelineFor(new Performance { MediaId = _media.Id, Short = true }));
    }

    [Fact]
    public void TimelineFor_NoPlanYet_IsNull()
        => Assert.Null(Plans().TimelineFor(new Performance { MediaId = _media.Id, Short = true }));

    [Fact]
    public void CarrySwitches_ACutWithinABarOfWhereItWas_KeepsItsSwitch()
    {
        var before = Plan(new ShortCut(20, 50, 0.9, 0, On: false));
        var after = Plan(new ShortCut(21, 50, 0.9, 0));

        Assert.False(ShortModePlans.CarrySwitches(before, after, barSeconds: 1).Cuts[0].On);
    }

    [Fact]
    public void CarrySwitches_ACutThatMovedFurther_IsOn()
    {
        var before = Plan(new ShortCut(20, 50, 0.9, 0, On: false));
        var after = Plan(new ShortCut(24, 50, 0.9, 0));

        Assert.True(ShortModePlans.CarrySwitches(before, after, barSeconds: 1).Cuts[0].On);
    }

    private static ShortPlan Plan(params ShortCut[] cuts)
        => new() { RulesVersion = 1, AudioHash = "x", DurationSeconds = 100, Cuts = cuts };

    private static TimedLyrics Lyrics(IReadOnlyList<double> bars) => new()
    {
        DurationSeconds = 100,
        Bounds = new LyricBox(0, 0, 100, 100),
        Bars = bars,
        Pages =
        [
            new LyricPage
            {
                ShowFromSeconds = 0,
                ShowUntilSeconds = 100,
                Lines = [new LyricLine { Syllables = [new LyricSyllable(0.5, 19, "la"), new LyricSyllable(60, 99, "da")] }],
            },
        ],
    };

    /// <summary>The same tone in every one-second bar, with a click on each beat.</summary>
    private static float[] LikeBars(int seconds)
    {
        const int rate = BarAnalysis.SampleRate;
        var samples = new float[seconds * rate];
        for (var n = 0; n < samples.Length; n++)
        {
            var inBar = n % rate;
            var click = inBar % (rate / 4) < 100 ? 0.8 : 0;
            samples[n] = (float)(0.3 * Math.Sin(2 * Math.PI * 220 * n / rate) + (click > 0 && n % 2 == 0 ? click : 0));
        }

        return samples;
    }
}
