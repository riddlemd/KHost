using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.MixerHelp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.MixerHelp;

/// <summary>Mixer help measures each singer's song once, as it loads, and compares its loudness with
/// tonight's other songs (every song measured so far before tonight's first).</summary>
public class MixerHelpServiceTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-06T03:00:00Z");

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly ISongToneReader _reader = Substitute.For<ISongToneReader>();
    private readonly IShowNightClock _night = Substitute.For<IShowNightClock>();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly TestOptionsMonitor<MixerHelpService.ServiceOptions> _options = new(new() { MixerHelp = true });
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mixer-help-" + Guid.NewGuid().ToString("N"));
    private readonly string _songs;
    private readonly List<MixerHelpChanged> _heard = [];
    private MixerHelpService _service;

    public MixerHelpServiceTests()
    {
        _songs = Path.Combine(_directory, "songs");
        Directory.CreateDirectory(_songs);
        _night.IsTonight(Arg.Any<DateTime>()).Returns(true);
        _broker.Subscribe<MixerHelpChanged>(m => { lock (_heard) _heard.Add(m); });
        _service = Build();
    }

    public void Dispose()
    {
        _service.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private MixerHelpService Build() => new(
        NullLogger<MixerHelpService>.Instance, _options, _reader, _broker, _night,
        new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), _time,
        Path.Combine(_directory, "kept"));

    private Media Song(string name, double lufs, int bytes = 10)
    {
        var path = Path.Combine(_songs, name + ".mp4");
        File.WriteAllBytes(path, new byte[bytes]);
        var media = new Media { Id = Guid.NewGuid(), Title = name, FilePath = path };
        _reader.MeasureAsync(Arg.Is<Media>(m => m.Id == media.Id), Arg.Any<CancellationToken>())
            .Returns(new SongTone(lufs, lufs - 4.8, lufs - 8.7, lufs - 19.6));
        return media;
    }

    private async Task SingAsync(Media media)
    {
        _playback.IsPlayingAd.Returns(false);
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid(), MediaId = media.Id });
        _playback.CurrentMedia.Returns(media);
        await _broker.PublishAsync(new PlaybackChanged());
        await _service.Pending;
    }

    [Fact]
    public async Task SingersSong_IsMeasuredAndAdvised()
    {
        var song = Song("War Pigs", -8.5);

        await SingAsync(song);

        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(song.Id));
        Assert.Equal(-8.5, _service.AdviceFor(song.Id)!.Tone.Lufs);
        Assert.Contains(new MixerHelpChanged(song.Id), _heard);
    }

    /// <summary>A measurement that never answers costs that song only: it gives up at the deadline,
    /// and the next singer's song is measured.</summary>
    [Fact]
    public async Task AMeasurementThatNeverAnswers_GivesUpAtTheDeadline_AndTheNextSongIsMeasured()
    {
        var hung = Song("War Pigs", -8.5);
        _reader.MeasureAsync(Arg.Is<Media>(m => m.Id == hung.Id), Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<SongTone?>().Task);
        var next = Song("Tom Sawyer", -9.5);

        _playback.IsPlayingAd.Returns(false);
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid(), MediaId = hung.Id });
        _playback.CurrentMedia.Returns(hung);
        await _broker.PublishAsync(new PlaybackChanged());
        for (var i = 0; i < 500 && !_reader.ReceivedCalls().Any(); i++) await Task.Delay(10);
        _time.Advance(MixerHelpService.MeasureDeadline);
        await _service.Pending.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(MixerHelpStatus.Unavailable, _service.StatusOf(hung.Id));

        await SingAsync(next).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(next.Id));
    }

    [Fact]
    public async Task Off_MeasuresNothingAndAdvisesNothing()
    {
        _options.Set(new() { MixerHelp = false });
        var song = Song("War Pigs", -8.5);

        await SingAsync(song);

        await _reader.DidNotReceiveWithAnyArgs().MeasureAsync(default!, default);
        Assert.Equal(MixerHelpStatus.Unknown, _service.StatusOf(song.Id));
        Assert.Null(_service.AdviceFor(song.Id));
    }

    [Fact]
    public async Task SwitchedOnMidSong_MeasuresTheSongOnNow()
    {
        _options.Set(new() { MixerHelp = false });
        var song = Song("War Pigs", -8.5);
        await SingAsync(song);

        _options.Set(new() { MixerHelp = true });
        await _service.Pending;

        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(song.Id));
        Assert.Contains(new MixerHelpChanged(Guid.Empty), _heard);
    }

    [Fact]
    public async Task Ad_IsNeverMeasured()
    {
        var ad = Song("Ad", -10);
        // Played between turns, with the last singer's turn still held.
        _playback.IsPlayingAd.Returns(true);
        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        _playback.CurrentMedia.Returns(ad);

        await _broker.PublishAsync(new PlaybackChanged());
        await _service.Pending;

        await _reader.DidNotReceiveWithAnyArgs().MeasureAsync(default!, default);
    }

    [Fact]
    public async Task SameSong_PausedAndResumed_IsMeasuredOnce()
    {
        var song = Song("War Pigs", -8.5);
        await SingAsync(song);

        await _broker.PublishAsync(new PlaybackChanged());
        await _broker.PublishAsync(new PlaybackChanged());
        await _service.Pending;

        await _reader.Received(1).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Measured_IsKeptForTheNextRun()
    {
        var song = Song("War Pigs", -8.5);
        await SingAsync(song);
        _service.Dispose();

        _service = Build();
        await SingAsync(song);

        await _reader.Received(1).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(song.Id));
    }

    [Fact]
    public async Task SongFileReplacedByADifferentOne_IsMeasuredAgain()
    {
        var song = Song("War Pigs", -8.5);
        await SingAsync(song);
        _service.Dispose();

        File.WriteAllBytes(song.FilePath, new byte[20]);
        _service = Build();
        await SingAsync(song);

        await _reader.Received(2).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A single-use KaraFun song's file is deleted once it has played; its measurement still
    /// holds, and the song is not read again (which fails, and would mark it unmeasurable).</summary>
    [Fact]
    public async Task SongFileGone_KeepsTheMeasurement()
    {
        var song = Song("Regulate", -14);
        await SingAsync(song);

        File.Delete(song.FilePath);
        await _broker.PublishAsync(new PlaybackChanged());
        await _service.Pending;

        await _reader.Received(1).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(song.Id));
    }

    [Fact]
    public async Task SongFileGone_AfterARestart_KeepsTheMeasurement()
    {
        var song = Song("Regulate", -14);
        await SingAsync(song);
        _service.Dispose();

        File.Delete(song.FilePath);
        _service = Build();
        await SingAsync(song);

        await _reader.Received(1).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
        Assert.NotNull(_service.AdviceFor(song.Id));
    }

    [Fact]
    public async Task NothingToMeasure_IsUnavailable_AndNotTriedAgainOnEveryChange()
    {
        var song = Song("Odd", -8.5);
        _reader.MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>()).Returns((SongTone?)null);

        await SingAsync(song);
        await _broker.PublishAsync(new PlaybackChanged());
        await _service.Pending;

        Assert.Equal(MixerHelpStatus.Unavailable, _service.StatusOf(song.Id));
        Assert.Null(_service.AdviceFor(song.Id));
        await _reader.Received(1).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A song measured while FFmpeg was missing is measured once FFmpeg is installed, the
    /// song on now straight away.</summary>
    [Fact]
    public async Task Unavailable_IsTriedAgain_OnceFFmpegChanges()
    {
        var song = Song("War Pigs", -8.5);
        _reader.MeasureAsync(Arg.Is<Media>(m => m.Id == song.Id), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SongTone?>(null), Task.FromResult<SongTone?>(new SongTone(-8.5, -13.3, -17.2, -28.1)));
        await SingAsync(song);
        Assert.Equal(MixerHelpStatus.Unavailable, _service.StatusOf(song.Id));

        await _broker.PublishAsync(new FFmpegChanged());
        await _service.Pending;

        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(song.Id));
        Assert.NotNull(_service.AdviceFor(song.Id));
    }

    /// <summary>Switching mixer help off and on is the host asking for it again.</summary>
    [Fact]
    public async Task Unavailable_IsTriedAgain_AfterSwitchingMixerHelpOffAndOn()
    {
        var song = Song("War Pigs", -8.5);
        _reader.MeasureAsync(Arg.Is<Media>(m => m.Id == song.Id), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SongTone?>(null), Task.FromResult<SongTone?>(new SongTone(-8.5, -13.3, -17.2, -28.1)));
        await SingAsync(song);
        Assert.Equal(MixerHelpStatus.Unavailable, _service.StatusOf(song.Id));

        _options.Set(new() { MixerHelp = false });
        _options.Set(new() { MixerHelp = true });
        await _service.Pending;
        await SingAsync(song);

        Assert.Equal(MixerHelpStatus.Ready, _service.StatusOf(song.Id));
        Assert.NotNull(_service.AdviceFor(song.Id));
        await _reader.Received(2).MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadThrows_IsUnavailable()
    {
        var song = Song("Odd", -8.5);
        _reader.MeasureAsync(Arg.Any<Media>(), Arg.Any<CancellationToken>()).Returns<SongTone?>(_ => throw new IOException("gone"));

        await SingAsync(song);

        Assert.Equal(MixerHelpStatus.Unavailable, _service.StatusOf(song.Id));
    }

    [Fact]
    public async Task FirstSongEver_HasNothingToCompareWith()
    {
        var song = Song("War Pigs", -8.5);

        await SingAsync(song);

        var advice = _service.AdviceFor(song.Id)!;
        Assert.Equal(MixerBaseline.None, advice.Baseline);
        Assert.Equal(0, advice.Gain.Move);
    }

    [Fact]
    public async Task Gain_ComparesWithTonightsOtherSongs()
    {
        await SingAsync(Song("A", -14));
        await SingAsync(Song("B", -12));
        var loud = Song("War Pigs", -8);

        await SingAsync(loud);

        var advice = _service.AdviceFor(loud.Id)!;
        Assert.Equal(MixerBaseline.Tonight, advice.Baseline);
        Assert.Equal(-13, advice.BaselineLufs);
        Assert.Equal(2, advice.BaselineSongs);
        Assert.Equal(-5, advice.Gain.Move);
    }

    [Fact]
    public async Task Gain_ASongSungTwiceTonight_CountsOnce()
    {
        var a = Song("A", -14);
        await SingAsync(a);
        await SingAsync(Song("B", -12));
        await SingAsync(a);
        var loud = Song("War Pigs", -8);

        await SingAsync(loud);

        Assert.Equal(2, _service.AdviceFor(loud.Id)!.BaselineSongs);
    }

    [Fact]
    public async Task Gain_BeforeTonightsFirstSong_ComparesWithEverySongMeasured()
    {
        var a = Song("A", -14);
        var b = Song("B", -12);
        var loud = Song("War Pigs", -8);
        await SingAsync(a);
        await SingAsync(b);
        await SingAsync(loud);
        _service.Dispose();

        // The next night: nothing played since the restart.
        _night.IsTonight(Arg.Any<DateTime>()).Returns(false);
        _service = Build();

        var advice = _service.AdviceFor(loud.Id)!;
        Assert.Equal(MixerBaseline.Library, advice.Baseline);
        Assert.Equal(-13, advice.BaselineLufs);
        Assert.Equal(2, advice.BaselineSongs);
    }

    [Fact]
    public async Task Gain_LastNightsSongs_AreNotTonights()
    {
        await SingAsync(Song("A", -20));
        _night.IsTonight(Arg.Any<DateTime>()).Returns(false);
        var loud = Song("War Pigs", -8);

        await SingAsync(loud);

        Assert.Equal(MixerBaseline.Library, _service.AdviceFor(loud.Id)!.Baseline);
    }
}
