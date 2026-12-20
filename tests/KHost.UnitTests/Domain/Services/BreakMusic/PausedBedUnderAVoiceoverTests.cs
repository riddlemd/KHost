using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.BreakMusic;

// A library bed the host paused shares the screen's one background element with an ad's voiceover
// (audit ads #7). The real service over the real library provider: the bug lives between the two.
// Only a bed the song (or ad) suspended is touched; a bed the host paused or stopped stays put, and
// the host's later Play must really play.
public class PausedBedUnderAVoiceoverTests : IDisposable
{
    private const string AudioScreenId = "screen-1";

    private readonly IMediaPoolService _pools = Substitute.For<IMediaPoolService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly IDisplayProvider _display = Substitute.For<IDisplayProvider>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly List<IScreenCommand> _sent = [];
    private readonly LocalScreenDisplayProvider _screens;
    private readonly LibraryBreakMusicProvider _provider;
    private readonly BreakMusicService _service;
    private readonly Guid _poolId = Guid.NewGuid();
    private readonly List<Media> _tracks = [];
    private int _opened;

    public PausedBedUnderAVoiceoverTests()
    {
        _display.Name.Returns("Test display");
        _display.ConnectedDeviceId.Returns(AudioScreenId);
        _display.LoadBackgroundAsync(
                Arg.Do<BackgroundLoad>(bed => { lock (_sent) _sent.Add(new LoadBackgroundCommand { StreamUrl = bed.StreamUrl, AutoPlay = bed.AutoPlay }); }),
                Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _display.PlayBackgroundAsync(Arg.Any<CancellationToken>())
            .Returns(_ => { lock (_sent) _sent.Add(new PlayBackgroundCommand()); return Task.CompletedTask; });
        _display.PauseBackgroundAsync(Arg.Any<CancellationToken>())
            .Returns(_ => { lock (_sent) _sent.Add(new PauseBackgroundCommand()); return Task.CompletedTask; });
        _display.StopBackgroundAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(call => { lock (_sent) _sent.Add(new StopBackgroundCommand { FadeDuration = call.ArgAt<TimeSpan?>(0) }); return Task.CompletedTask; });

        // Each open is its own session, so a reload is told apart from the stream it replaced.
        _streams.OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var n = Interlocked.Increment(ref _opened);
                return Task.FromResult(new MediaStreamSession
                {
                    Id = $"bed-{n}",
                    SourcePath = call.ArgAt<string>(0),
                    PlaylistUrl = $"http://host/media/bed-{n}/stream.m3u8",
                    StartOffset = TimeSpan.Zero,
                    Pitch = 0,
                    Tempo = 0,
                });
            });

        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(new Venue
        {
            Id = Guid.NewGuid(), Name = "The Bar", Settings = new Venue.VenueSettings { BreakMusicPoolId = _poolId },
        }));

        // Two tracks in turn, so "the next track" and "the same track" can be told apart.
        _tracks.Add(Track("First"));
        _tracks.Add(Track("Second"));
        var turn = 0;
        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>())
            .Returns(_ => Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = _tracks[turn++ % _tracks.Count].Id }));

        _screens = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], Substitute.For<IMessageBroker>());
        _provider = new LibraryBreakMusicProvider(
            NullLogger<LibraryBreakMusicProvider>.Instance, _pools, _media, _streams, [_display, _screens], _venues, _broker);

        var options = new TestOptionsMonitor<BreakMusicService.ServiceOptions>(new BreakMusicService.ServiceOptions());
        _service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [_provider], options, _broker, _venues);
    }

    public void Dispose()
    {
        _service.Dispose();
        _provider.Dispose();
        GC.SuppressFinalize(this);
    }

    private Media Track(string title)
    {
        var media = new Media { Id = Guid.NewGuid(), FilePath = $"/media/{title}.mp3", Title = title, Status = MediaStatus.Ready, Type = MediaType.Audio };
        _media.ReadAsync(media.Id).Returns(Task.FromResult<Media?>(media));
        return media;
    }

    private IScreenCommand[] Sent()
    {
        lock (_sent) return [.. _sent];
    }

    private LoadBackgroundCommand[] Loads() => [.. Sent().OfType<LoadBackgroundCommand>()];

    private void RaiseBackgroundEnded()
        => _screenServer.StateReceived += Raise.EventWith(_screenServer, new ScreenStateReceivedEventArgs
        {
            ScreenId = AudioScreenId,
            State = new ScreenBackgroundState { HasEnded = true },
        });

    /// <summary>What PlaybackService.PlayAdAsync and the ad's end do to break music for a still with
    /// a voiceover; the voiceover itself (AdChannels) loads into, and its end stops, the same element.</summary>
    private async Task AVoiceoverAdAsync(bool voiceoverRunsOut)
    {
        await _service.SuspendForBackgroundAudioAsync();

        if (voiceoverRunsOut)
        {
            // The screen reports the element's end: that is the voiceover's, not the bed's. Not waited
            // for: the report reaches the bed at once, and a bed that took it as its own would have
            // loaded its next track before the raise returned.
            RaiseBackgroundEnded();
        }

        await _service.RestoreAsync();
    }

    private async Task PausedBedAsync()
    {
        await _service.InitializeAsync();
        Assert.True(await _service.StartAsync());
        await _service.PauseAsync();
        Assert.Single(Loads());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APausedBed_StaysPausedThroughTheAd(bool voiceoverRunsOut)
    {
        await PausedBedAsync();

        await AVoiceoverAdAsync(voiceoverRunsOut);

        Assert.Equal(BreakMusicState.Paused, _service.State);
        Assert.Single(Loads());                                     // nothing started behind the host's back
        Assert.Equal("First", _service.CurrentTrack?.Title);        // still the track the host paused
    }

    /// <summary>The voiceover took the element (and the ad's end emptied it): Play loads the paused
    /// track again rather than playing an element with nothing in it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APausedBed_PlayAfterTheAd_ReloadsThePausedTrack(bool voiceoverRunsOut)
    {
        await PausedBedAsync();
        await AVoiceoverAdAsync(voiceoverRunsOut);

        await _service.ResumeAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
        var loads = Loads();
        Assert.Equal(2, loads.Length);
        Assert.True(loads[1].AutoPlay);
        Assert.NotEqual(loads[0].StreamUrl, loads[1].StreamUrl);   // a fresh stream ...
        await _streams.Received(2).OpenAsync(_tracks[0].FilePath, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>());
        Assert.Equal("First", _service.CurrentTrack?.Title);        // ... of the same track
    }

    /// <summary>The paused track's encode is closed once the voiceover takes its element: nobody can
    /// hear it until Play reloads it.</summary>
    [Fact]
    public async Task APausedBed_ItsStreamIsClosedWhenTheVoiceoverTakesTheElement()
    {
        await PausedBedAsync();

        await _service.SuspendForBackgroundAudioAsync();

        await _streams.Received(1).CloseAsync("bed-1");
    }

    /// <summary>Stop pressed on the paused bed during the ad: the element holds the voiceover, which
    /// the bed's stop must not cut.</summary>
    [Fact]
    public async Task APausedBed_StoppedDuringTheAd_LeavesTheVoiceoverAlone()
    {
        await PausedBedAsync();
        await _service.SuspendForBackgroundAudioAsync();

        await _service.StopAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
        Assert.Empty(Sent().OfType<StopBackgroundCommand>());
        Assert.Null(_service.CurrentTrack);
    }

    /// <summary>Control: a paused bed with no ad in between resumes its own stream, unreloaded.</summary>
    [Fact]
    public async Task APausedBed_WithNoAd_ResumesWhereItWas()
    {
        await PausedBedAsync();

        await _service.ResumeAsync();

        Assert.Single(Loads());
        Assert.IsType<PlayBackgroundCommand>(Sent().Last());
    }

    /// <summary>Skip on the paused bed after the voiceover took its element, with nothing left in the
    /// playlist that opens: the bed ends Stopped with no track, never Playing over silence under the
    /// title it was paused on.</summary>
    [Fact]
    public async Task APausedBed_SkippedAfterTheAdWithNothingThatOpens_EndsStopped()
    {
        await PausedBedAsync();
        await AVoiceoverAdAsync(voiceoverRunsOut: true);
        foreach (var track in _tracks)
            _media.ReadAsync(track.Id).Returns(Task.FromResult<Media?>(null));

        await _service.SkipAsync();

        // The provider's track change is adopted off the skip's own turn.
        var until = DateTime.UtcNow.AddSeconds(3);
        while (_service.State != BreakMusicState.Stopped && DateTime.UtcNow < until)
            await Task.Delay(10);

        Assert.Equal(BreakMusicState.Stopped, _service.State);
        Assert.Null(_service.CurrentTrack);
        Assert.Single(Loads());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoppedBed_StaysStoppedThroughTheAd(bool voiceoverRunsOut)
    {
        await _service.InitializeAsync();
        await _service.StartAsync();
        await _service.StopAsync();

        await AVoiceoverAdAsync(voiceoverRunsOut);

        Assert.Equal(BreakMusicState.Stopped, _service.State);
        Assert.Single(Loads());
    }

    /// <summary>A bed that was playing comes back after the ad as before (#24): stopped for the
    /// voiceover, started again on the next track.</summary>
    [Fact]
    public async Task APlayingBed_ComesBackAfterTheAd()
    {
        await _service.InitializeAsync();
        await _service.StartAsync();

        await _service.SuspendForBackgroundAudioAsync();
        Assert.Equal(BreakMusicState.Suspended, _service.State);

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
        Assert.Equal(2, Loads().Length);
        Assert.Equal("Second", _service.CurrentTrack?.Title);
    }

    /// <summary>A bed playing in another app (Spotify, YouTube Music) never shares the element: a
    /// paused one is not touched at all.</summary>
    [Fact]
    public async Task APausedBedInAnotherApp_IsNotTouched()
    {
        var elsewhere = Substitute.For<IBreakMusicProvider>();
        elsewhere.SourceName.Returns("Spotify");
        elsewhere.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        var options = new TestOptionsMonitor<BreakMusicService.ServiceOptions>(new BreakMusicService.ServiceOptions { Provider = "Spotify" });
        using var service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [elsewhere], options, _broker, _venues);
        await service.InitializeAsync();
        await service.StartAsync();
        await service.PauseAsync();
        elsewhere.ClearReceivedCalls();

        await service.SuspendForBackgroundAudioAsync();
        await service.RestoreAsync();

        Assert.Equal(BreakMusicState.Paused, service.State);
        Assert.DoesNotContain(elsewhere.ReceivedCalls(), c => c.GetMethodInfo().Name is "StopAsync" or "StartAsync" or "ResumeAsync" or "SkipAsync" or "MuteAsync");
    }
}
