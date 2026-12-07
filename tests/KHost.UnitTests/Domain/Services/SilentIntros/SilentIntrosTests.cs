using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.SilentIntros;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.SilentIntros;

/// <summary>App Settings → Playback → "Skip a silent intro": each queued song is measured once, ahead
/// of its turn, and starts where its sound does.</summary>
public class SilentIntrosTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-silent-intros-{Guid.NewGuid():n}");
    private readonly ISilentIntroReader _reader = Substitute.For<ISilentIntroReader>();
    private readonly ISongTiming _timing = Substitute.For<ISongTiming>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly TestOptionsMonitor<PlaybackService.ServiceOptions> _options = new(new() { LeadInGraceSeconds = 5 });
    private readonly Media _creep;
    private SilentIntroService? _service;

    public SilentIntrosTests()
    {
        Directory.CreateDirectory(_directory);
        var file = Path.Combine(_directory, "creep.mp3");
        File.WriteAllBytes(file, new byte[1234]);
        _creep = new Media { Id = Guid.NewGuid(), FilePath = file, Title = "Creep", Status = MediaStatus.Ready };
        _reader.SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>()).Returns(25.0);
        _timing.GetTimingAsWrittenAsync(file, Arg.Any<CancellationToken>()).Returns(WordsAt(40));
        _performances.ReadQueuedAsync().Returns(_ => []);
        _media.ReadAsync(_creep.Id).Returns(_creep);
    }

    public void Dispose()
    {
        _service?.Dispose();
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private SilentIntroService Service() => _service ??= New();

    private SilentIntroService New()
        => new(NullLogger<SilentIntroService>.Instance, _options, _reader, _timing, _broker,
            new ServiceCollection().AddSingleton(_performances).AddSingleton(_media).BuildServiceProvider(),
            Path.Combine(_directory, "measured"));

    private static TimedLyrics WordsAt(double seconds) => new()
    {
        DurationSeconds = 240,
        Bounds = new LyricBox(0, 0, 640, 360),
        Pages = [new LyricPage { ShowFromSeconds = seconds - 2, ShowUntilSeconds = seconds + 4,
            Lines = [new LyricLine { Position = new LyricBox(0, 0, 100, 20), Syllables = [new LyricSyllable(seconds, seconds + 1, "But")] }] }],
    };

    private async Task MeasuredAsync()
    {
        await Service().MeasureAsync(_creep);
    }

    [Fact]
    public void IsOnUntilTurnedOff() => Assert.True(new PlaybackService.ServiceOptions().TrimSilentIntros);

    [Fact]
    public async Task AMeasuredSong_StartsWhereItsSoundDoes()
    {
        await MeasuredAsync();

        Assert.Equal(TimeSpan.FromSeconds(25), await Service().StartForAsync(_creep));
    }

    [Fact]
    public async Task TheRunUpBeforeTheWords_IsTheLeadInGrace()
    {
        _timing.GetTimingAsWrittenAsync(_creep.FilePath, Arg.Any<CancellationToken>()).Returns(WordsAt(27));
        await MeasuredAsync();

        Assert.Equal(TimeSpan.FromSeconds(22), await Service().StartForAsync(_creep));
    }

    [Fact]
    public async Task TurnedOff_EverySongStartsAtTheTop()
    {
        await MeasuredAsync();
        _options.Set(new() { TrimSilentIntros = false, LeadInGraceSeconds = 5 });

        Assert.Equal(TimeSpan.Zero, await Service().StartForAsync(_creep));
    }

    /// <summary>Measuring takes a few seconds, which a song being loaded cannot wait for: it plays from
    /// the top, and is measured for next time.</summary>
    [Fact]
    public async Task ASongNotYetMeasured_StartsAtTheTop_AndIsMeasuredForNextTime()
    {
        Assert.Equal(TimeSpan.Zero, await Service().StartForAsync(_creep));

        await Service().SettledAsync();
        Assert.Equal(TimeSpan.FromSeconds(25), await Service().StartForAsync(_creep));
    }

    [Fact]
    public async Task QueuedSongs_AreMeasuredAheadOfTheirTurn()
    {
        _performances.ReadQueuedAsync().Returns([new Performance { SingerId = Guid.NewGuid(), MediaId = _creep.Id }]);

        Service();
        await _broker.PublishAsync(new PerformancesChanged());
        await Service().SettledAsync();

        await _reader.Received(1).SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>());
        Assert.Equal(TimeSpan.FromSeconds(25), await Service().StartForAsync(_creep));
    }

    /// <summary>A song still downloading has no file to read yet; it is measured once it is ready.</summary>
    [Fact]
    public async Task AQueuedSongStillDownloading_IsLeftUntilItIsReady()
    {
        _creep.Status = MediaStatus.Downloading;
        _performances.ReadQueuedAsync().Returns([new Performance { SingerId = Guid.NewGuid(), MediaId = _creep.Id }]);

        Service();
        await _broker.PublishAsync(new PerformancesChanged());
        await Service().SettledAsync();
        await _reader.DidNotReceive().SoundStartsAtAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());

        _creep.Status = MediaStatus.Ready;
        await _broker.PublishAsync(new DownloadsChanged());
        await Service().SettledAsync();
        await _reader.Received(1).SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ASong_IsMeasuredOnce_AndRemembered()
    {
        await MeasuredAsync();
        await MeasuredAsync();
        _service!.Dispose();
        _service = New();

        Assert.Equal(TimeSpan.FromSeconds(25), await Service().StartForAsync(_creep));
        await _reader.Received(1).SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>());
    }

    /// <summary>A different file under the same song (a re-download) is measured again.</summary>
    [Fact]
    public async Task AChangedFile_IsMeasuredAgain()
    {
        await MeasuredAsync();
        File.WriteAllBytes(_creep.FilePath, new byte[99]);
        _reader.SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>()).Returns(0.0);

        Assert.Equal(TimeSpan.Zero, await Service().StartForAsync(_creep));
        await Service().SettledAsync();
        await _reader.Received(2).SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>());
    }

    /// <summary>A song that could not be read just now (no FFmpeg, a provider having a bad day) plays
    /// from the top and is tried again next time.</summary>
    [Fact]
    public async Task ASongThatCouldNotBeRead_StartsAtTheTop_AndIsTriedAgain()
    {
        _reader.SoundStartsAtAsync(_creep, Arg.Any<CancellationToken>()).Returns(_ => throw new IOException("busy"), _ => Task.FromResult<double?>(25));

        await MeasuredAsync();
        Assert.Equal(TimeSpan.Zero, await Service().StartForAsync(_creep));

        await Service().SettledAsync();
        Assert.Equal(TimeSpan.FromSeconds(25), await Service().StartForAsync(_creep));
    }

    [Fact]
    public async Task WordsThatCannotBeRead_AreTreatedAsAPictureSong()
    {
        _timing.GetTimingAsWrittenAsync(_creep.FilePath, Arg.Any<CancellationToken>()).Returns<Task<TimedLyrics?>>(_ => throw new IOException("busy"));
        await MeasuredAsync();

        Assert.Equal(TimeSpan.FromSeconds(20), await Service().StartForAsync(_creep));
    }
}
