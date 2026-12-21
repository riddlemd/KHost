using System.Collections.Concurrent;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Messaging;
using KHost.Abstractions.Messaging.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.Domain.Services.BreakMusic;

// Suspend must respect what the host set (a bed paused on purpose must not come back on the
// song's behalf), and restore must bring back only what suspend took away.
public class BreakMusicServiceTests : IDisposable
{
    private readonly IBreakMusicProvider _provider = Substitute.For<IBreakMusicProvider>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IOptionsMonitor<BreakMusicService.ServiceOptions> _options = Substitute.For<IOptionsMonitor<BreakMusicService.ServiceOptions>>();
    private readonly BreakMusicService.ServiceOptions _appSettings = new();
    private readonly BreakMusicService _service;

    public BreakMusicServiceTests()
    {
        _provider.SourceName.Returns(nameof(LibraryBreakMusicProvider));
        _provider.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(null));
        _options.CurrentValue.Returns(_ => _appSettings);

        _provider.DisplayName.Returns("Jukebox");

        _service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [_provider], _options, _broker, _venues, _flash);
    }

    public void Dispose()
    {
        _service.Dispose();
        GC.SuppressFinalize(this);
    }

    private void VenueChooses(BreakMusicDuringSong duringSong)
        => _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(
            new Venue { Name = "Test", Settings = new Venue.VenueSettings { BreakMusicDuringSong = duringSong } }));

    private async Task PlayingAsync()
    {
        await _service.InitializeAsync();
        await _service.StartAsync();
    }

    [Fact]
    public async Task AProviderThatRanOut_IsShownStopped()
    {
        await PlayingAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<BreakMusicPlayback?>(BreakMusicPlayback.Stopped));

        var changed = new TaskCompletionSource();
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ => changed.TrySetResult());
        await _broker.PublishAsync(new BreakMusicTrackChanged(nameof(LibraryBreakMusicProvider)));
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    [Fact]
    public async Task SuspendAsync_StaysSuspended_WhenTheProvidersStopAnnouncesTheTrackGone()
    {
        // The library provider announces from inside its stop, before this service has recorded the
        // suspend, and reads Stopped from then on; adopting that would lose the bed for the night.
        await PlayingAsync();
        var stopped = false;
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<BreakMusicPlayback?>(stopped ? BreakMusicPlayback.Stopped : null));
        _provider.StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            stopped = true;
            await _broker.PublishAsync(new BreakMusicTrackChanged(nameof(LibraryBreakMusicProvider)));
            await Task.Delay(50);
        });

        var changes = 0;
        var settled = new TaskCompletionSource();
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ => { if (++changes == 2) settled.TrySetResult(); });

        await _service.SuspendAsync();
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    [Fact]
    public async Task StartAsync_WhileASongHasTheRoom_IsRefused()
    {
        // The bed was the one thing that could reach the room from the host's own button over a
        // singer; PlaybackService refuses ads the same way.
        await _service.InitializeAsync();
        await _service.SuspendAsync();

        var started = await _service.StartAsync();

        Assert.False(started);
        Assert.NotEqual(BreakMusicState.Playing, _service.State);
        await _provider.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResumeAsync_WhileASongHasTheRoom_IsRefused()
    {
        // The path the button actually takes when the bed was paused. A song loading over a paused
        // bed leaves it paused, not suspended, so Suspend's own state check never fires.
        await PlayingAsync();
        await _service.PauseAsync();
        await _service.SuspendAsync();

        await _service.ResumeAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
        await _provider.DidNotReceive().ResumeAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkipAsync_WhileASongHasTheRoom_IsRefused()
    {
        // Skipping starts the next track on every provider, so it reaches the room exactly as
        // Resume does.
        await PlayingAsync();
        await _service.PauseAsync();
        await _service.SuspendAsync();

        await _service.SkipAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResumeAsync_OnceTheSongIsOver_ResumesNormally()
    {
        await PlayingAsync();
        await _service.PauseAsync();
        await _service.SuspendAsync();
        await _service.RestoreAsync();

        await _service.ResumeAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task StartAsync_AfterTheSongHandsTheRoomBack_PlaysAgain()
    {
        await _service.InitializeAsync();
        await _service.SuspendAsync();
        await _service.RestoreAsync();

        Assert.True(await _service.StartAsync());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task RestoreAsync_AfterABedThatWasPlaying_BringsItBack()
    {
        // Restore starts the bed through StartAsync, so the refusal has to be lifted before that
        // call rather than after it, or the automatic return never happens.
        await PlayingAsync();
        await _service.SuspendAsync();

        Assert.Equal(BreakMusicState.Suspended, _service.State);

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public void NewService_StartsStopped()
    {
        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    [Fact]
    public async Task InitializeAsync_WithNoStoredProvider_FallsBackToTheOnlyOne()
    {
        await _service.InitializeAsync();

        Assert.Same(_provider, _service.ActiveProvider);
    }

    // Plugins register after the domain today, so the built-in happens to be first, but a venue's
    // default must not rest on that. A plugin ahead of it in the list must not become the default.
    [Fact]
    public async Task InitializeAsync_WithAPluginProviderRegisteredFirst_StillDefaultsToTheBuiltIn()
    {
        var plugin = Substitute.For<IBreakMusicProvider>();
        plugin.SourceName.Returns("SpotifyProvider");

        var library = new LibraryBreakMusicProvider(
            NullLogger<LibraryBreakMusicProvider>.Instance,
            Substitute.For<IMediaPoolService>(),
            Substitute.For<IMediaService>(),
            Substitute.For<IMediaStreamService>(),
            [Substitute.For<IDisplayProvider>()],
            _venues, _broker);

        using var service = new BreakMusicService(
            NullLogger<BreakMusicService>.Instance, [plugin, library], _options, _broker);

        await service.InitializeAsync();

        Assert.Same(library, service.ActiveProvider);
    }

    [Fact]
    public async Task SetActiveProviderAsync_NamesAPluginProvider_SwitchesToIt()
    {
        var plugin = Substitute.For<IBreakMusicProvider>();
        plugin.SourceName.Returns("SpotifyProvider");

        using var service = new BreakMusicService(
            NullLogger<BreakMusicService>.Instance, [_provider, plugin], _options, _broker);

        await service.InitializeAsync();
        await service.SetActiveProviderAsync("SpotifyProvider");

        Assert.Same(plugin, service.ActiveProvider);
    }

    [Fact]
    public async Task InitializeAsync_WithAnUnknownStoredProvider_FallsBackRatherThanLeavingNone()
    {
        _appSettings.Provider = "SomePluginThatIsGone";

        await _service.InitializeAsync();

        Assert.Same(_provider, _service.ActiveProvider);
    }

    [Fact]
    public async Task StartAsync_WhenTheProviderHasNothingToPlay_StaysStopped()
    {
        _provider.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        await _service.InitializeAsync();

        Assert.False(await _service.StartAsync());
        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    [Fact]
    public async Task StartAsync_NeverSetsAVolume()
    {
        await _service.InitializeAsync();
        _provider.ClearReceivedCalls();

        await _service.StartAsync();

        await _provider.DidNotReceive().SetVolumeAsync(Arg.Any<float>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_AppSettingsNamesAMode_PlaysIt()
    {
        var jukebox = Substitute.For<IBreakMusicProvider>();
        jukebox.SourceName.Returns("JukeboxProvider");
        _appSettings.Provider = "JukeboxProvider";
        using var service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [_provider, jukebox], _options, _broker);

        await service.InitializeAsync();

        Assert.Same(jukebox, service.ActiveProvider);
    }

    // Without a lock guarding every transition (not just StartAsync), a StopAsync racing a
    // still-in-flight StartAsync could run to completion first and then be overwritten when the
    // provider's StartAsync finally returns and sets State back to Playing — losing the stop.
    [Fact]
    public async Task StartAsync_RacingWithStopAsync_DoesNotLoseTheStop()
    {
        var entered = new TaskCompletionSource();
        var gate = new TaskCompletionSource();

        _provider.StartAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            entered.TrySetResult();
            await gate.Task;
            return true;
        });

        await _service.InitializeAsync();

        var startTask = _service.StartAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopTask = _service.StopAsync();

        // StopAsync must be blocked behind the lock StartAsync is holding, not racing ahead of it.
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(stopTask.IsCompleted);

        gate.SetResult();
        await Task.WhenAll(startTask, stopTask).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    [Fact]
    public void LibraryProvider_IsTheOneNamedForTheBuiltIn()
        => Assert.Same(_provider, _service.LibraryProvider);

    /// <summary>Null rather than a stand-in, so a page hides instead of misreporting a mode.</summary>
    [Fact]
    public void LibraryProvider_IsNullWhenNothingLoadedIsIt()
    {
        var other = Substitute.For<IBreakMusicProvider>();
        other.SourceName.Returns("JukeboxProvider");

        using var service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [other], _options, _broker);

        Assert.Null(service.LibraryProvider);
    }

    [Fact]
    public async Task PauseAsync_FromPlaying_Pauses()
    {
        await PlayingAsync();

        await _service.PauseAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
        await _provider.Received(1).PauseAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PauseAsync_WhenStopped_DoesNothing()
    {
        await _service.InitializeAsync();

        await _service.PauseAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
        await _provider.DidNotReceive().PauseAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SuspendAsync_WhilePlaying_StopsTheProviderWithTheVenuesFade()
    {
        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(new Venue { Name = "Bar", Settings = new Venue.VenueSettings { BreakMusicFadeSeconds = 3 } }));
        await PlayingAsync();

        await _service.SuspendAsync();

        Assert.Equal(BreakMusicState.Suspended, _service.State);
        await _provider.Received(1).StopAsync(TimeSpan.FromSeconds(3), Arg.Any<CancellationToken>());
    }

    // The contract promises a provider never sees a negative fade, whatever the overlay says.
    [Fact]
    public async Task SuspendAsync_WithANegativeFadeConfigured_StopsWithNone()
    {
        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(new Venue { Name = "Bar", Settings = new Venue.VenueSettings { BreakMusicFadeSeconds = -2 } }));
        await PlayingAsync();

        await _service.SuspendAsync();

        await _provider.Received(1).StopAsync(TimeSpan.Zero, Arg.Any<CancellationToken>());
    }

    // The host paused it deliberately, so the song ending must not undo that.
    [Fact]
    public async Task SuspendAsync_WhilePaused_LeavesItPaused()
    {
        await PlayingAsync();
        await _service.PauseAsync();

        await _service.SuspendAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
    }

    // A provider driving another app outlives this process. Starting at Stopped left the console
    // saying the bed was off while the room could hear it.
    [Fact]
    public async Task InitializeAsync_ProviderIsAlreadyPlaying_AdoptsThat()
    {
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(BreakMusicPlayback.Playing);

        await _service.InitializeAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task InitializeAsync_ProviderIsPaused_AdoptsThat()
    {
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(BreakMusicPlayback.Paused);

        await _service.InitializeAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
    }

    // Null is "cannot tell", which is not the same as "nothing is playing".
    [Fact]
    public async Task InitializeAsync_ProviderCannotTell_LeavesTheStateAlone()
    {
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns((BreakMusicPlayback?)null);

        await _service.InitializeAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    // The console must still come up when the other app will not answer.
    [Fact]
    public async Task InitializeAsync_ProviderThrowsOnTheLook_StillInitialises()
    {
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>())
            .Returns<BreakMusicPlayback?>(_ => throw new InvalidOperationException("no"));

        await _service.InitializeAsync();

        Assert.Equal(_provider, _service.ActiveProvider);
    }

    // The read runs off the broker's chain, so the announcement that follows it is what says the
    // service has caught up. Waiting on that rather than on a delay keeps this from being a race.
    private async Task PublishProviderMovedAsync()
    {
        var caughtUp = new TaskCompletionSource();
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ => caughtUp.TrySetResult());

        await _broker.PublishAsync(new BreakMusicTrackChanged(nameof(LibraryBreakMusicProvider)));

        await caughtUp.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // What a host pressing pause in the other app's own window looks like from here: the provider
    // says it moved, and this service asks what it moved to rather than assuming a track change.
    [Fact]
    public async Task ProviderAnnouncesItMoved_TransportChangedToo_FollowsIt()
    {
        await PlayingAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(BreakMusicPlayback.Paused);

        await PublishProviderMovedAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
    }

    // Suspended is this service's own doing and the song that caused it is still playing. A
    // provider going quiet underneath must not be read as the host wanting the bed back.
    [Fact]
    public async Task ProviderAnnouncesItMoved_WhileSuspended_StaysSuspended()
    {
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(BreakMusicPlayback.Stopped);

        await PublishProviderMovedAsync();

        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    // An ad in the gap after a song suspends again over a provider this service already stopped,
    // which a provider driving another app reports as Paused.
    [Fact]
    public async Task SuspendAsync_WhileAlreadySuspended_RestoreStillBringsTheBedBack()
    {
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(BreakMusicPlayback.Paused);

        await _service.SuspendAsync();
        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    // The song was going to play over the top of music this service never started.
    [Fact]
    public async Task SuspendAsync_ProviderIsPlayingButThisStateSaysStopped_SuspendsAnyway()
    {
        await _service.InitializeAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(BreakMusicPlayback.Playing);

        await _service.SuspendAsync();

        Assert.Equal(BreakMusicState.Suspended, _service.State);
        await _provider.Received(1).StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestoreAsync_AfterSuspendingFromPlaying_PlaysAgain()
    {
        await PlayingAsync();
        await _service.SuspendAsync();

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task RestoreAsync_AfterTheHostPausedIt_LeavesItPaused()
    {
        await PlayingAsync();
        await _service.PauseAsync();
        await _service.SuspendAsync();

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Paused, _service.State);
    }

    [Fact]
    public async Task RestoreAsync_WhenItWasNeverSuspended_DoesNotStartIt()
    {
        await _service.InitializeAsync();

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
        await _provider.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
    }

    // Two songs in a row: the second suspend has nothing to take, so the second restore has
    // nothing to give back either.
    [Fact]
    public async Task RestoreAsync_CalledTwice_OnlyStartsOnce()
    {
        await PlayingAsync();
        await _service.SuspendAsync();

        await _service.RestoreAsync();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestoreAsync_WhenThePoolHasRunDry_EndsStoppedRatherThanSuspended()
    {
        await PlayingAsync();
        await _service.SuspendAsync();

        _provider.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    // --- what a song does to break music (the venue's BreakMusicDuringSong) ---

    [Fact]
    public async Task RestoreAsync_SameTrack_CarriesOnWithIt()
    {
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestoreAsync_NewTrack_ComesBackOnTheNextTrack()
    {
        VenueChooses(BreakMusicDuringSong.NewTrack);
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).SkipAsync(Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    /// <summary>Read from the selected venue when it acts: a venue switched or saved mid-song decides
    /// what comes back.</summary>
    [Fact]
    public async Task RestoreAsync_VenueChangedToSameTrackDuringTheSong_StartsRatherThanSkips()
    {
        VenueChooses(BreakMusicDuringSong.NewTrack);
        await PlayingAsync();
        await _service.SuspendAsync();
        VenueChooses(BreakMusicDuringSong.SameTrack);
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoVenueService_StopsAndCarriesOnWithTheSameTrack()
    {
        using var service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [_provider], _options, _broker);
        await service.InitializeAsync();
        await service.StartAsync();
        await service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await service.RestoreAsync();

        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestoreAsync_NewTrack_AfterTheHostPausedIt_SkipsNothing()
    {
        VenueChooses(BreakMusicDuringSong.NewTrack);
        await PlayingAsync();
        await _service.PauseAsync();
        await _service.SuspendAsync();

        await _service.RestoreAsync();

        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Paused, _service.State);
    }

    // A provider whose skip does nothing from a stop must not leave the bed silent while the console says Playing.
    [Fact]
    public async Task RestoreAsync_NewTrack_SkipLeavesItSilent_StartsItInstead()
    {
        VenueChooses(BreakMusicDuringSong.NewTrack);
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<BreakMusicPlayback?>(BreakMusicPlayback.Paused));
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).SkipAsync(Arg.Any<CancellationToken>());
        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task RestoreAsync_NewTrack_SkipThrows_StartsItInstead()
    {
        VenueChooses(BreakMusicDuringSong.NewTrack);
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.SkipAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("no next track")));
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    // --- kept playing silently through a song (venue: KeepPlayingSilent) ---

    private static readonly TimeSpan Fade = TimeSpan.FromSeconds(BreakMusicFade.DefaultSeconds);

    private void Silent(bool providerCan = true)
    {
        VenueChooses(BreakMusicDuringSong.KeepPlayingSilent);
        _provider.MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(providerCan));
    }

    [Fact]
    public async Task SuspendAsync_KeepPlayingSilent_MutesRatherThanStops()
    {
        Silent();
        await PlayingAsync();

        await _service.SuspendAsync();

        await _provider.Received(1).MuteAsync(Fade, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    [Fact]
    public async Task SuspendAsync_KeepPlayingSilent_ProviderCannot_StopsItAsBefore()
    {
        Silent(providerCan: false);
        await PlayingAsync();

        await _service.SuspendAsync();

        await _provider.Received(1).StopAsync(Fade, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    [Fact]
    public async Task SuspendAsync_KeepPlayingSilent_MuteThrows_StopsItAsBefore()
    {
        Silent();
        _provider.MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new InvalidOperationException("no level control")));
        await PlayingAsync();

        await _service.SuspendAsync();

        await _provider.Received(1).StopAsync(Fade, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    [Fact]
    public async Task SuspendAsync_KeepPlayingSilent_APausedBed_IsLeftPaused()
    {
        Silent();
        await PlayingAsync();
        await _service.PauseAsync();

        await _service.SuspendAsync();

        await _provider.DidNotReceive().MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Paused, _service.State);
    }

    // --- an ad's voiceover on the background channel (#24) ---

    // The library bed and a voiceover share the screen's one background element, which keeps its
    // mute for the next source: a muted bed would take the voiceover down to nothing with it.
    private (BreakMusicService Service, IBreakMusicProvider Provider) OnTheBackgroundChannel()
    {
        var provider = Substitute.For<IBreakMusicProvider, IPlaysOnTheBackgroundChannel>();
        provider.SourceName.Returns(nameof(LibraryBreakMusicProvider));
        provider.DisplayName.Returns("Jukebox");
        provider.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        provider.MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));

        return (new BreakMusicService(NullLogger<BreakMusicService>.Instance, [provider], _options, _broker, _venues, _flash), provider);
    }

    [Fact]
    public async Task SuspendForBackgroundAudio_KeepPlayingSilent_ABedOnTheChannel_IsStoppedNotMuted()
    {
        VenueChooses(BreakMusicDuringSong.KeepPlayingSilent);
        var (service, provider) = OnTheBackgroundChannel();
        using var _ = service;
        await service.InitializeAsync();
        await service.StartAsync();

        await service.SuspendForBackgroundAudioAsync();

        await provider.DidNotReceive().MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        await provider.Received(1).StopAsync(Fade, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, service.State);
    }

    [Fact]
    public async Task SuspendForBackgroundAudio_KeepPlayingSilent_ABedPlayingElsewhere_IsStillMuted()
    {
        // Spotify or YouTube Music play in another app, so a voiceover on the screen is heard anyway.
        Silent();
        await PlayingAsync();

        await _service.SuspendForBackgroundAudioAsync();

        await _provider.Received(1).MuteAsync(Fade, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SuspendForBackgroundAudio_ABedAlreadyMutedForTheSong_IsStopped()
    {
        // An ad in the gap after a song: the bed is still muted from the song when the voiceover loads.
        VenueChooses(BreakMusicDuringSong.KeepPlayingSilent);
        var (service, provider) = OnTheBackgroundChannel();
        using var _ = service;
        await service.InitializeAsync();
        await service.StartAsync();
        await service.SuspendAsync();
        await provider.Received(1).MuteAsync(Fade, Arg.Any<CancellationToken>());

        await service.SuspendForBackgroundAudioAsync();

        await provider.Received(1).StopAsync(Fade, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, service.State);
    }

    [Fact]
    public async Task RestoreAsync_AfterTheVoiceover_StartsTheBedRatherThanUnmutingAStoppedChannel()
    {
        VenueChooses(BreakMusicDuringSong.KeepPlayingSilent);
        var (service, provider) = OnTheBackgroundChannel();
        using var _ = service;
        await service.InitializeAsync();
        await service.StartAsync();
        await service.SuspendAsync();
        await service.SuspendForBackgroundAudioAsync();
        provider.ClearReceivedCalls();

        await service.RestoreAsync();

        await provider.DidNotReceive().UnmuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        await provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, service.State);
    }

    [Fact]
    public async Task SuspendForBackgroundAudio_APausedBed_IsLeftPaused()
    {
        VenueChooses(BreakMusicDuringSong.KeepPlayingSilent);
        var (service, provider) = OnTheBackgroundChannel();
        using var _ = service;
        await service.InitializeAsync();
        await service.StartAsync();
        await service.PauseAsync();

        await service.SuspendForBackgroundAudioAsync();

        await provider.DidNotReceive().StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Paused, service.State);
    }

    [Fact]
    public async Task RestoreAsync_AfterAMute_BringsItBackUpWhereItGotTo()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).UnmuteAsync(Fade, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    /// <summary>What came down is what goes back up: a setting changed mid-song must not leave the
    /// bed silent with the console showing it playing.</summary>
    [Fact]
    public async Task RestoreAsync_AfterAMute_SettingChangedDuringTheSong_StillUnmutes()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        VenueChooses(BreakMusicDuringSong.NewTrack);
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).UnmuteAsync(Fade, Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestoreAsync_StoppedForTheSong_SettingTurnedOnMeanwhile_StartsItAsBefore()
    {
        await PlayingAsync();
        await _service.SuspendAsync();
        Silent();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        await _provider.DidNotReceive().UnmuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A bed that could not come back up is stopped (putting its level back) and started
    /// afresh, rather than left silent while the console says Playing.</summary>
    [Fact]
    public async Task RestoreAsync_AfterAMute_UnmuteThrows_StopsAndStartsItAfresh()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.UnmuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("app gone")));
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        Received.InOrder(() =>
        {
            _provider.StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
            _provider.StartAsync(Arg.Any<CancellationToken>());
        });
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    /// <summary>The playlist ran out under the singer: there is nothing to bring back up.</summary>
    [Fact]
    public async Task RestoreAsync_AfterAMute_NothingLeftPlaying_StartsItInstead()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ReadPlaybackAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<BreakMusicPlayback?>(BreakMusicPlayback.Stopped));
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task StopAsync_WhileMuted_ThenRestore_StaysStopped()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();

        await _service.StopAsync();
        await _service.RestoreAsync();

        await _provider.DidNotReceive().UnmuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    /// <summary>A bed the host stopped while silenced, then started again, is playing out loud: KHost
    /// closing must leave it alone like any other.</summary>
    [Fact]
    public async Task StopIfSilencedAsync_StoppedWhileMutedThenStartedAgain_LeavesItAlone()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        await _service.StopAsync();
        await _service.RestoreAsync();
        await _service.StartAsync();
        _provider.ClearReceivedCalls();

        await _service.StopIfSilencedAsync();

        await _provider.DidNotReceive().StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>KHost closing under a singer must not leave another app playing turned down to nothing.</summary>
    [Fact]
    public async Task StopIfSilencedAsync_WhileMuted_StopsIt()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await _service.StopIfSilencedAsync();

        await _provider.Received(1).StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    /// <summary>Break music can outlive KHost on purpose; only a silenced one is touched on close.</summary>
    [Theory]
    [InlineData(BreakMusicDuringSong.KeepPlayingSilent, false)]
    [InlineData(BreakMusicDuringSong.SameTrack, true)]
    public async Task StopIfSilencedAsync_NotMuted_LeavesItAlone(BreakMusicDuringSong duringSong, bool suspended)
    {
        Silent();
        VenueChooses(duringSong);
        await PlayingAsync();
        if (suspended) await _service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await _service.StopIfSilencedAsync();

        await _provider.DidNotReceive().StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StopAsync_ThenRestore_DoesNotBringItBack()
    {
        await PlayingAsync();
        await _service.StopAsync();

        await _service.RestoreAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    [Fact]
    public async Task SkipAsync_WhenStopped_DoesNothing()
    {
        await _service.InitializeAsync();

        await _service.SkipAsync();

        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkipAsync_WhilePlaying_AsksTheProvider()
    {
        await PlayingAsync();

        await _service.SkipAsync();

        await _provider.Received(1).SkipAsync(Arg.Any<CancellationToken>());
    }

    // Skipping starts the next track on any provider (a media-key next resumes a paused Spotify),
    // so staying Paused left the bar offering play while the room could already hear music.
    [Fact]
    public async Task SkipAsync_WhilePaused_ReportsPlaying()
    {
        await PlayingAsync();
        await _service.PauseAsync();

        await _service.SkipAsync();

        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    // Suspended is break music yielding to a singer. Promoting it would claim the bed is playing
    // over the song, and it comes back on its own when the song ends.
    [Fact]
    public async Task SkipAsync_WhileSuspended_StaysSuspended()
    {
        await PlayingAsync();
        await _service.SuspendAsync();

        await _service.SkipAsync();

        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    [Fact]
    public async Task StartAsync_AnnouncesBreakMusicChanged()
    {
        await _service.InitializeAsync();

        var raised = 0;
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ => raised++);

        await _service.StartAsync();

        Assert.Equal(1, raised);
    }

    // Announced off the broker's chain now, so the count is taken once it has actually landed
    // rather than the instant the publish returns.
    [Fact]
    public async Task TrackChangedOnTheActiveProvider_AnnouncesBreakMusicChanged()
    {
        await _service.InitializeAsync();

        var raised = 0;
        var landed = new TaskCompletionSource();
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ =>
        {
            raised++;
            landed.TrySetResult();
        });

        await _broker.PublishAsync(new BreakMusicTrackChanged(_provider.SourceName));
        await landed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, raised);
    }

    // A provider still winding down must not redraw the console with its own track. The redraw is
    // announced off the broker's chain, so the count is taken once a change from the active
    // provider, published after the foreign one, has landed. Each publish carries a tag through
    // the execution context, which the handler's Task.Run and its announcement inherit, so the
    // wait is for that announcement in particular and a late one from the foreign change shows.
    [Fact]
    public async Task TrackChangedOnAnotherProvider_IsIgnored()
    {
        await _service.InitializeAsync();

        var from = new AsyncLocal<string?>();
        var announcedFor = new ConcurrentQueue<string?>();
        var activeLanded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ =>
        {
            announcedFor.Enqueue(from.Value);
            if (from.Value == "active")
                activeLanded.TrySetResult();
        });

        await PublishTaggedAsync(from, "foreign", new BreakMusicTrackChanged("SomeOtherProvider"));
        await PublishTaggedAsync(from, "active", new BreakMusicTrackChanged(nameof(LibraryBreakMusicProvider)));
        await activeLanded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["active"], announcedFor);
    }

    /// <summary>Publishes with <paramref name="from"/> set for this call only: an async method's
    /// change to an <see cref="AsyncLocal{T}"/> does not reach its caller.</summary>
    private async Task PublishTaggedAsync(AsyncLocal<string?> from, string tag, BreakMusicTrackChanged message)
    {
        from.Value = tag;
        await _broker.PublishAsync(message);
    }

    [Fact]
    public async Task CurrentTrack_ComesFromTheActiveProvider()
    {
        _provider.CurrentTrack.Returns(new BreakMusicTrack { Title = "Bed Track", Artist = "Someone" });

        await _service.InitializeAsync();

        Assert.Equal("Bed Track", _service.CurrentTrack?.Title);
    }

    // --- a provider or venue read that fails while a song takes the room ---

    private void TheProviderWillNotStop()
        => _provider.StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("app not answering")));

    private void TheVenueCannotBeRead()
        => _venues.ReadSelectedVenueAsync().Returns(Task.FromException<Venue?>(new InvalidOperationException("database is locked")));

    /// <summary>The song loads behind this: a provider that will not stop must not hold every song
    /// back. Stopped, not Suspended, so the song's end does not try to start it again.</summary>
    [Fact]
    public async Task SuspendAsync_TheProviderWillNotStop_CarriesOnAndShowsItStopped()
    {
        await PlayingAsync();
        TheProviderWillNotStop();

        await _service.SuspendAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    [Fact]
    public async Task SuspendAsync_TheProviderWillNotStop_TellsTheHostWhereToPauseIt()
    {
        await PlayingAsync();
        TheProviderWillNotStop();

        await _service.SuspendAsync();

        _flash.Received(1).Show(Arg.Is<string>(text => text.Contains("Jukebox")), FlashType.Warning);
    }

    [Fact]
    public async Task SuspendAsync_TheProviderWillNotStop_AnnouncesTheChange()
    {
        await PlayingAsync();
        TheProviderWillNotStop();
        var raised = 0;
        using var subscription = _broker.Subscribe<BreakMusicChanged>(_ => raised++);

        await _service.SuspendAsync();

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task SuspendAsync_TheProviderWillNotStop_TheSongsEndLeavesItAlone()
    {
        await PlayingAsync();
        TheProviderWillNotStop();
        await _service.SuspendAsync();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Stopped, _service.State);
    }

    /// <summary>Silent first, then the ordinary stop, and neither works.</summary>
    [Fact]
    public async Task SuspendAsync_KeepPlayingSilent_NeitherMuteNorStopWorks_CarriesOnAndShowsItStopped()
    {
        Silent();
        _provider.MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new InvalidOperationException("no level control")));
        await PlayingAsync();
        TheProviderWillNotStop();

        await _service.SuspendAsync();

        Assert.Equal(BreakMusicState.Stopped, _service.State);
        _flash.Received(1).Show(Arg.Any<string>(), FlashType.Warning);
    }

    [Fact]
    public async Task SuspendAsync_TheVenueCannotBeRead_StopsItOverTheDefaultFade()
    {
        await PlayingAsync();
        TheVenueCannotBeRead();

        await _service.SuspendAsync();

        await _provider.Received(1).StopAsync(Fade, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }

    [Fact]
    public async Task RestoreAsync_TheVenueCannotBeRead_StartsTheSameTrack()
    {
        VenueChooses(BreakMusicDuringSong.NewTrack);
        await PlayingAsync();
        await _service.SuspendAsync();
        TheVenueCannotBeRead();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.DidNotReceive().SkipAsync(Arg.Any<CancellationToken>());
        await _provider.Received(1).StartAsync(Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }

    [Fact]
    public async Task RestoreAsync_AfterAMute_TheVenueCannotBeRead_BringsItBackOverTheDefaultFade()
    {
        Silent();
        await PlayingAsync();
        await _service.SuspendAsync();
        TheVenueCannotBeRead();
        _provider.ClearReceivedCalls();

        await _service.RestoreAsync();

        await _provider.Received(1).UnmuteAsync(Fade, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Playing, _service.State);
    }
}
