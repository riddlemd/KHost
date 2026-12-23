using KHost.Domain.Services.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using KHost.Abstractions.Messaging;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Abstractions.Messaging.Messages;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.BreakMusic;

public class LibraryBreakMusicProviderTests : IDisposable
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

    private readonly Guid _poolId = Guid.NewGuid();
    private readonly Guid _venueId = Guid.NewGuid();

    public LibraryBreakMusicProviderTests()
    {
        // The bed goes to whatever the song is coming out of now, so the display is what records
        // it. Rebuilt into commands rather than asserted per method, so the assertions below still
        // read as "what did the room get", which is the question they were always asking.
        _display.Name.Returns("Test display");
        _display.ConnectedDeviceId.Returns(AudioScreenId);
        _display.LoadBackgroundAsync(
                Arg.Do<BackgroundLoad>(bed => _sent.Add(new LoadBackgroundCommand { StreamUrl = bed.StreamUrl, AutoPlay = bed.AutoPlay })),
                Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _display.PlayBackgroundAsync(Arg.Any<CancellationToken>())
            .Returns(_ => { _sent.Add(new PlayBackgroundCommand()); return Task.CompletedTask; });
        _display.PauseBackgroundAsync(Arg.Any<CancellationToken>())
            .Returns(_ => { _sent.Add(new PauseBackgroundCommand()); return Task.CompletedTask; });
        _display.StopBackgroundAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(call => { _sent.Add(new StopBackgroundCommand { FadeDuration = call.ArgAt<TimeSpan?>(0) }); return Task.CompletedTask; });

        // The song's channel and its level are recorded too, so a test asking that the bed left
        // them alone can see it if it did not.
        _display.PauseAsync(Arg.Any<CancellationToken>())
            .Returns(_ => { _sent.Add(new PauseCommand()); return Task.CompletedTask; });
        _display.StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(call => { _sent.Add(new StopCommand { FadeDuration = call.ArgAt<TimeSpan?>(0) }); return Task.CompletedTask; });
        _display.SetVolumeAsync(Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call => { _sent.Add(new SetVolumeCommand { Volume = call.ArgAt<float>(0) }); return Task.CompletedTask; });

        // Anything that reaches the screens directly, a channel level included, lands here as well.
        _screenServer.BroadcastCommandAsync(Arg.Any<IScreenCommand>())
            .Returns(call => { _sent.Add(call.Arg<IScreenCommand>()); return Task.CompletedTask; });
        _screenServer.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>())
            .Returns(call => { _sent.Add(call.Arg<IScreenCommand>()); return Task.FromResult(true); });

        _streams.OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new MediaStreamSession
            {
                Id = "bed-stream",
                SourcePath = call.ArgAt<string>(0),
                PlaylistUrl = "http://host/media/bed-stream/stream.m3u8",
                StartOffset = TimeSpan.Zero,
                Pitch = 0,
                Tempo = 0,
            }));

        // Registered beside the display and never connected: it is only here to say when the bed
        // ran out, which the screens report and nothing else does.
        _screens = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], Substitute.For<IMessageBroker>());

        _provider = new LibraryBreakMusicProvider(
            NullLogger<LibraryBreakMusicProvider>.Instance,
            _pools, _media, _streams, [_display, _screens], _venues, _broker);
    }

    private void RaiseBackgroundEnded()
        => _screenServer.StateReceived += Raise.EventWith(_screenServer, new ScreenStateReceivedEventArgs
        {
            ScreenId = AudioScreenId,
            State = new ScreenBackgroundState { HasEnded = true },
        });

    private async Task<bool> WaitForLoadsAsync(int count)
    {
        for (var i = 0; i < 100; i++)
        {
            if (_sent.OfType<LoadBackgroundCommand>().Count() >= count) return true;
            await Task.Delay(10);
        }

        return false;
    }

    // --- kept playing silently under a singer ---

    /// <summary>A display that can silence a bed and keep it playing (the screens).</summary>
    private (LibraryBreakMusicProvider Provider, IDisplayProvider Display) MutingSetup()
    {
        var display = Substitute.For<IDisplayProvider, IMutesBackground>();
        display.Name.Returns("Muting display");
        display.ConnectedDeviceId.Returns(AudioScreenId);

        var provider = new LibraryBreakMusicProvider(
            NullLogger<LibraryBreakMusicProvider>.Instance,
            _pools, _media, _streams, [display, _screens], _venues, _broker);
        return (provider, display);
    }

    // Its bed plays on the screen's background channel, where an ad's voiceover also loads (#24).
    [Fact]
    public void PlaysOnTheBackgroundChannel()
        => Assert.True(typeof(IPlaysOnTheBackgroundChannel).IsAssignableFrom(typeof(LibraryBreakMusicProvider)));

    [Fact]
    public async Task Mute_WhilePlayingOnAScreenThatCan_SilencesItWithoutStopping()
    {
        VenueWithPool(_poolId);
        PoolYields();
        var (provider, display) = MutingSetup();
        using var _ = provider;
        await provider.StartAsync();

        Assert.True(await provider.MuteAsync(TimeSpan.FromSeconds(2)));

        await ((IMutesBackground)display).Received(1).MuteBackgroundAsync(true, TimeSpan.FromSeconds(2), Arg.Any<CancellationToken>());
        await display.DidNotReceive().StopBackgroundAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
        await _streams.DidNotReceive().CloseAsync(Arg.Any<string>());
        Assert.NotNull(provider.CurrentTrack);
    }

    [Fact]
    public async Task Unmute_BringsItBackUpOverTheFade()
    {
        VenueWithPool(_poolId);
        PoolYields();
        var (provider, display) = MutingSetup();
        using var _ = provider;
        await provider.StartAsync();
        await provider.MuteAsync(TimeSpan.FromSeconds(2));

        await provider.UnmuteAsync(TimeSpan.FromSeconds(3));

        await ((IMutesBackground)display).Received(1).MuteBackgroundAsync(false, TimeSpan.FromSeconds(3), Arg.Any<CancellationToken>());
    }

    /// <summary>A television that can only stop the bed says so, and the host stops it as before.</summary>
    [Fact]
    public async Task Mute_OnADisplayThatCannot_SaysItCannot()
    {
        VenueWithPool(_poolId);
        PoolYields();
        await _provider.StartAsync();

        Assert.False(await _provider.MuteAsync(TimeSpan.FromSeconds(2)));
        Assert.Empty(_sent.OfType<StopBackgroundCommand>());
    }

    [Fact]
    public async Task Mute_WithNothingPlaying_SaysItCannot()
    {
        var (provider, display) = MutingSetup();
        using var _ = provider;

        Assert.False(await provider.MuteAsync(TimeSpan.FromSeconds(2)));
        await ((IMutesBackground)display).DidNotReceive().MuteBackgroundAsync(Arg.Any<bool>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Mute_TheScreenRefuses_SaysItCannot()
    {
        VenueWithPool(_poolId);
        PoolYields();
        var (provider, display) = MutingSetup();
        using var _ = provider;
        await provider.StartAsync();
        ((IMutesBackground)display).MuteBackgroundAsync(Arg.Any<bool>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("screen gone")));

        Assert.False(await provider.MuteAsync(TimeSpan.FromSeconds(2)));
    }

    // --- rising in rather than arriving at full ---

    /// <summary>A display that can fade a bed in (the screens), with the break music fade set to 2 s.</summary>
    private (LibraryBreakMusicProvider Provider, IDisplayProvider Display) FadingSetup()
    {
        var display = Substitute.For<IDisplayProvider, IFadesInBackground>();
        display.Name.Returns("Fading display");
        display.ConnectedDeviceId.Returns(AudioScreenId);

        var settings = Substitute.For<IBreakMusicSettings>();
        settings.FadeDuration.Returns(TimeSpan.FromSeconds(2));

        var provider = new LibraryBreakMusicProvider(
            NullLogger<LibraryBreakMusicProvider>.Instance,
            _pools, _media, _streams, [display, _screens], _venues, _broker, settings);
        return (provider, display);
    }

    /// <summary>Starting (the host's play, or the bed coming back after a song) rises over the break
    /// music fade, as every other provider's start does.</summary>
    [Fact]
    public async Task Start_OnADisplayThatFadesIn_RisesOverTheBreakMusicFade()
    {
        VenueWithPool(_poolId);
        PoolYields();
        var (provider, display) = FadingSetup();
        using var _ = provider;

        Assert.True(await provider.StartAsync());

        await ((IFadesInBackground)display).Received(1).LoadBackgroundAsync(
            Arg.Is<BackgroundLoad>(b => b.AutoPlay), TimeSpan.FromSeconds(2), Arg.Any<CancellationToken>());
        await display.DidNotReceive().LoadBackgroundAsync(Arg.Any<BackgroundLoad>(), Arg.Any<CancellationToken>());
    }

    /// <summary>One track following another needs no rise: the last one ran out on its own.</summary>
    [Fact]
    public async Task TheNextTrack_AfterOneRanOut_StartsWithoutAFade()
    {
        VenueWithPool(_poolId);
        PoolYields();
        var (provider, display) = FadingSetup();
        using var _ = provider;
        await provider.StartAsync();

        RaiseBackgroundEnded();

        for (var i = 0; i < 100 && !display.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDisplayProvider.LoadBackgroundAsync) && c.GetArguments().Length == 2); i++)
            await Task.Delay(10);
        await display.Received(1).LoadBackgroundAsync(Arg.Any<BackgroundLoad>(), Arg.Any<CancellationToken>());
        await ((IFadesInBackground)display).Received(1).LoadBackgroundAsync(Arg.Any<BackgroundLoad>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A host's skip is a jump to the next track, not a start.</summary>
    [Fact]
    public async Task Skip_StartsTheNextTrackWithoutAFade()
    {
        VenueWithPool(_poolId);
        PoolYields();
        var (provider, display) = FadingSetup();
        using var _ = provider;
        await provider.StartAsync();

        await provider.SkipAsync();

        await display.Received(1).LoadBackgroundAsync(Arg.Any<BackgroundLoad>(), Arg.Any<CancellationToken>());
    }

    /// <summary>The pool owes another track once the screen says the last one played out.</summary>
    [Fact]
    public async Task TheScreenSaysTheBedEnded_PlaysTheNextTrack()
    {
        VenueWithPool(_poolId);
        PoolYields();
        await _provider.StartAsync();

        RaiseBackgroundEnded();

        Assert.True(await WaitForLoadsAsync(2));
    }

    /// <summary>A stopped bed ending is not a reason to start another.</summary>
    [Fact]
    public async Task TheScreenSaysTheBedEnded_AfterAStop_PlaysNothing()
    {
        VenueWithPool(_poolId);
        PoolYields();
        await _provider.StartAsync();
        await _provider.StopAsync();

        RaiseBackgroundEnded();

        // The end is handled on the raising thread, and nothing it would await is pending, so a
        // second load would already be here.
        Assert.True(_sent.OfType<LoadBackgroundCommand>().Count() < 2);
    }

    /// <summary>A song's suspend can hold the lock while the end report arrives; the bed must stay
    /// stopped once it lets go, not start again under the singer.</summary>
    [Fact]
    public async Task TheScreenSaysTheBedEnded_WhileAStopIsUnderway_PlaysNothingAfterIt()
    {
        VenueWithPool(_poolId);
        PoolYields();
        await _provider.StartAsync();

        var stopGate = new TaskCompletionSource();
        _display.StopBackgroundAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { _sent.Add(new StopBackgroundCommand()); return stopGate.Task; });

        var stop = _provider.StopAsync(TimeSpan.FromSeconds(1));
        RaiseBackgroundEnded();
        stopGate.SetResult();
        await stop;
        await Task.Delay(200);

        Assert.Single(_sent.OfType<LoadBackgroundCommand>());
        Assert.IsType<StopBackgroundCommand>(_sent[^1]);
        Assert.Null(_provider.CurrentTrack);
    }

    [Fact]
    public async Task TheScreenSaysTheBedEnded_NextPickNotReady_PlaysTheOneAfter()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();

        var gone = MediaWith("Gone", MediaStatus.Broken);
        var next = MediaWith("Next", MediaStatus.Ready);
        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>()).Returns(
            Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = gone.Id }),
            Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = next.Id }));

        RaiseBackgroundEnded();

        Assert.True(await WaitForLoadsAsync(2));
        Assert.Equal("Next", _provider.CurrentTrack?.Title);
    }

    [Fact]
    public async Task TheScreenSaysTheBedEnded_NothingReadyAfterIt_ClearsTheTrackAndClosesItsStream()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();
        PoolYields("Gone", MediaStatus.Broken);

        var announced = 0;
        using var subscription = _broker.Subscribe<BreakMusicTrackChanged>(_ => announced++);

        RaiseBackgroundEnded();

        Assert.True(await WaitForAsync(() => _provider.CurrentTrack is null));
        await _streams.Received(1).CloseAsync("bed-stream");
        Assert.Equal(1, announced);
        Assert.Single(_sent.OfType<LoadBackgroundCommand>());
    }

    [Fact]
    public async Task ReadPlaybackAsync_AfterTheBedRanOut_SaysStopped()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();
        Assert.Null(await ((IBreakMusicProvider)_provider).ReadPlaybackAsync());

        PoolYields("Gone", MediaStatus.NotDownloaded);
        RaiseBackgroundEnded();
        Assert.True(await WaitForAsync(() => _provider.CurrentTrack is null));

        Assert.Equal(BreakMusicPlayback.Stopped, await ((IBreakMusicProvider)_provider).ReadPlaybackAsync());
    }

    // --- a Ready track whose file will not open ---

    /// <summary>The pool hands out <paramref name="tracks"/> in turn, the last one again after that.</summary>
    private void PoolYieldsInTurn(params Media[] tracks)
        => _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>()).Returns(
            Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = tracks[0].Id }),
            [.. tracks.Skip(1).Select(t => Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = t.Id }))]);

    private void WillNotOpen(Media media)
        => _streams.OpenAsync(media.FilePath, Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MediaStreamSession>(new IOException("file is unreadable")));

    private void NothingWillOpen()
        => _streams.OpenAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AudioMix?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MediaStreamSession>(new IOException("file is unreadable")));

    /// <summary>The bed coming back after a song starts this way: one bad file in the pool must not
    /// keep it off, or throw out of the song's end.</summary>
    [Fact]
    public async Task StartAsync_ThePickWillNotOpen_PlaysTheNextOne()
    {
        VenueWithPool(_poolId);
        var bad = MediaWith("Bad", MediaStatus.Ready);
        var good = MediaWith("Good", MediaStatus.Ready);
        PoolYieldsInTurn(bad, good);
        WillNotOpen(bad);

        Assert.True(await _provider.StartAsync());

        Assert.Equal("Good", _provider.CurrentTrack?.Title);
        Assert.Single(_sent.OfType<LoadBackgroundCommand>());
    }

    [Fact]
    public async Task StartAsync_NoPickWillOpen_GivesUpWithinTheLimit()
    {
        VenueWithPool(_poolId);
        PoolYields();
        NothingWillOpen();

        Assert.False(await _provider.StartAsync());

        await _pools.Received(10).SelectNextAsync(_poolId, Arg.Any<Guid?>());
        Assert.Null(_provider.CurrentTrack);
        Assert.Empty(_sent.OfType<LoadBackgroundCommand>());
    }

    /// <summary>Passed over for not being Ready or for not opening, a pick spends the same budget.</summary>
    [Fact]
    public async Task StartAsync_NotReadyAndUnopenablePicks_ShareTheOneLimit()
    {
        VenueWithPool(_poolId);
        var gone = MediaWith("Gone", MediaStatus.Broken);
        var bad = MediaWith("Bad", MediaStatus.Ready);
        PoolYieldsInTurn(gone, gone, gone, gone, gone, bad);
        WillNotOpen(bad);

        Assert.False(await _provider.StartAsync());

        await _pools.Received(10).SelectNextAsync(_poolId, Arg.Any<Guid?>());
    }

    [Fact]
    public async Task TheScreenSaysTheBedEnded_NextPickWillNotOpen_PlaysTheOneAfter()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();

        var bad = MediaWith("Bad", MediaStatus.Ready);
        var next = MediaWith("Next", MediaStatus.Ready);
        PoolYieldsInTurn(bad, next);
        WillNotOpen(bad);

        RaiseBackgroundEnded();

        Assert.True(await WaitForLoadsAsync(2));
        Assert.Equal("Next", _provider.CurrentTrack?.Title);
    }

    /// <summary>The playing track's stream is closed before the next opens, so when none opens the bed
    /// has stopped: the room, the card and the console must all say so.</summary>
    [Fact]
    public async Task SkipAsync_NoPickWillOpen_StopsTheBedAndSaysSo()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();
        NothingWillOpen();
        var announced = 0;
        using var subscription = _broker.Subscribe<BreakMusicTrackChanged>(_ => announced++);

        await _provider.SkipAsync();

        Assert.Null(_provider.CurrentTrack);
        Assert.IsType<StopBackgroundCommand>(_sent[^1]);
        Assert.Equal(1, announced);
    }

    [Fact]
    public async Task SkipAsync_ThePickWillNotOpenAndThePoolRunsDry_StopsTheBed()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();
        var bad = MediaWith("Bad", MediaStatus.Ready);
        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>()).Returns(
            Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = bad.Id }),
            Task.FromResult<MediaPoolEntry?>(null));
        WillNotOpen(bad);

        await _provider.SkipAsync();

        Assert.Null(_provider.CurrentTrack);
        Assert.IsType<StopBackgroundCommand>(_sent[^1]);
    }

    [Fact]
    public async Task TheScreenSaysTheBedEnded_NoPickWillOpen_ClearsTheTrackAndSaysSoOnce()
    {
        VenueWithPool(_poolId);
        PoolYields("First");
        await _provider.StartAsync();
        NothingWillOpen();
        var announced = 0;
        using var subscription = _broker.Subscribe<BreakMusicTrackChanged>(_ => announced++);

        RaiseBackgroundEnded();

        Assert.True(await WaitForAsync(() => _provider.CurrentTrack is null));
        await Task.Delay(50);
        Assert.Equal(1, announced);
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }

        return false;
    }

    private Media MediaWith(string title, MediaStatus status)
    {
        var media = new Media { Id = Guid.NewGuid(), FilePath = $"/media/{title}.mp3", Title = title, Status = status, Type = MediaType.Audio };
        _media.ReadAsync(media.Id).Returns(Task.FromResult<Media?>(media));
        return media;
    }

    public void Dispose()
    {
        _provider.Dispose();
        GC.SuppressFinalize(this);
    }

    private void VenueWithPool(Guid? poolId)
        => _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(new Venue
        {
            Id = _venueId,
            Name = "The Bar",
            Settings = new Venue.VenueSettings { BreakMusicPoolId = poolId },
        }));

    private Media PoolYields(string title = "Bed Track", MediaStatus status = MediaStatus.Ready)
    {
        var media = new Media
        {
            Id = Guid.NewGuid(),
            FilePath = "/media/bed.mp3",
            Title = title,
            Artist = "Someone",
            Status = status,
            Type = MediaType.Audio,
        };

        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>())
            .Returns(Task.FromResult<MediaPoolEntry?>(new MediaPoolEntry { MediaId = media.Id }));
        _media.ReadAsync(media.Id).Returns(Task.FromResult<Media?>(media));

        return media;
    }

    [Fact]
    public async Task StartAsync_WithNoPoolChosen_DoesNotPlay()
    {
        VenueWithPool(null);

        Assert.False(await _provider.StartAsync());
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task StartAsync_WhenThePoolIsEmpty_DoesNotPlay()
    {
        VenueWithPool(_poolId);
        _pools.SelectNextAsync(_poolId, Arg.Any<Guid?>()).Returns(Task.FromResult<MediaPoolEntry?>(null));

        Assert.False(await _provider.StartAsync());
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task StartAsync_LoadsTheTrackOnTheBackgroundChannel()
    {
        VenueWithPool(_poolId);
        PoolYields();

        Assert.True(await _provider.StartAsync());

        var load = Assert.IsType<LoadBackgroundCommand>(_sent[0]);
        Assert.Equal("http://host/media/bed-stream/stream.m3u8", load.StreamUrl);
    }

    // The console redraws off this message alone since the provider raises no event; a provider
    // that plays without announcing leaves the panel showing the previous track forever.
    [Fact]
    public async Task StartAsync_AnnouncesTheTrackUnderItsOwnSourceName()
    {
        VenueWithPool(_poolId);
        PoolYields();

        var announced = new List<string>();
        using var subscription = _broker.Subscribe<BreakMusicTrackChanged>(m => announced.Add(m.ProviderSourceName));

        Assert.True(await _provider.StartAsync());

        Assert.Equal([_provider.SourceName], announced);
    }

    [Fact]
    public async Task StartAsync_SendsToTheDisplayRatherThanBroadcasting()
    {
        VenueWithPool(_poolId);
        PoolYields();

        await _provider.StartAsync();

        await _display.Received().LoadBackgroundAsync(Arg.Any<BackgroundLoad>(), Arg.Any<CancellationToken>());
        await _screenServer.DidNotReceive().BroadcastCommandAsync(Arg.Any<IScreenCommand>());
    }

    [Fact]
    public async Task StartAsync_WithNothingConnected_DoesNotPlayAndClosesTheStream()
    {
        VenueWithPool(_poolId);
        PoolYields();
        _display.ConnectedDeviceId.Returns((string?)null);

        Assert.False(await _provider.StartAsync());

        // The encode opened before the send was refused; leaving it running burns CPU on a
        // track nobody can hear.
        await _streams.Received(1).CloseAsync("bed-stream");
    }

    [Fact]
    public async Task StartAsync_SkipsMediaThatIsNotReady()
    {
        VenueWithPool(_poolId);
        PoolYields(status: MediaStatus.Broken);

        Assert.False(await _provider.StartAsync());
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task StartAsync_ReportsTheTrackItPlayed()
    {
        VenueWithPool(_poolId);
        PoolYields("Elevator Jazz");

        await _provider.StartAsync();

        Assert.Equal("Elevator Jazz", _provider.CurrentTrack?.Title);
    }

    [Fact]
    public async Task SkipAsync_ClosesTheOldStreamBeforeOpeningTheNext()
    {
        VenueWithPool(_poolId);
        PoolYields();
        await _provider.StartAsync();

        await _provider.SkipAsync();

        await _streams.Received(1).CloseAsync("bed-stream");
    }

    [Fact]
    public async Task StopAsync_ClearsTheTrackAndClosesTheStream()
    {
        VenueWithPool(_poolId);
        PoolYields();
        await _provider.StartAsync();

        await _provider.StopAsync();

        Assert.Null(_provider.CurrentTrack);
        await _streams.Received(1).CloseAsync("bed-stream");
        Assert.Contains(_sent, c => c is StopBackgroundCommand);
    }

    // This provider's audio rides the display's second channel, whose level the display sets from
    // the venue alongside the song's. Setting it here too would be a second place for one number.
    [Fact]
    public async Task SetVolumeAsync_SendsNothing()
    {
        await _provider.SetVolumeAsync(0.3f);

        Assert.Empty(_sent);
        await _display.DidNotReceive().SetVolumeAsync(Arg.Any<float>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayingATrack_DoesNotSetTheChannelVolume()
    {
        VenueWithPool(_poolId);
        PoolYields();

        await _provider.StartAsync();

        // Control: the track did reach the display, so its volume could have gone with it.
        Assert.Contains(_sent, c => c is LoadBackgroundCommand);
        Assert.DoesNotContain(_sent, c => c is SetVolumeCommand or SetBackgroundVolumeCommand);
        await _display.DidNotReceive().SetVolumeAsync(Arg.Any<float>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PauseAsync_SendsPauseOnTheBackgroundChannelOnly()
    {
        await _provider.PauseAsync();

        Assert.IsType<PauseBackgroundCommand>(Assert.Single(_sent));
        await _display.DidNotReceive().PauseAsync(Arg.Any<CancellationToken>());
        await _display.DidNotReceive().StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
    }
}
