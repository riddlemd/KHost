using KHost.Domain.Services.BreakMusic;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.IPC.SignalR.Contracts;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.QrCodes;
using KHost.Domain.Services.ShortMode;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

public class LocalScreenDisplayProviderTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(50);

    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly IMessageBroker _broker = Substitute.For<IMessageBroker>();
    private readonly LocalScreenDisplayProvider _provider;

    // What the screen is drawn from, for the tests that follow a change message to the screen.
    private readonly MessageBroker _realBroker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly IUpNextService _upNext = Substitute.For<IUpNextService>();
    private readonly Venue.VenueSettings _settings = new() { MarqueeEnabled = true, MarqueeMessage = "Tonight" };
    private readonly IQrCodeOfferService _qrCodes = Substitute.For<IQrCodeOfferService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IMediaService _library = Substitute.For<IMediaService>();
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private readonly ITimedLyricsService _timedLyrics = Substitute.For<ITimedLyricsService>();

    public LocalScreenDisplayProviderTests()
    {
        _upNext.ReadAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UpNextEntry>)[]);
        _qrCodes.ReadOfferAsync(Arg.Any<CancellationToken>()).Returns((QrCodeOffer?)null);
        _breakMusic.State.Returns(BreakMusicState.Stopped);
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = _settings });
        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
        _streams.BuildImageUrl(Arg.Any<Guid>()).Returns(call => $"http://host/media/image/{call.Arg<Guid>()}");

        _provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], _broker);
    }

    /// <summary>Wired to a real broker and to what each overlay is built from, as the host wires it.</summary>
    /// <remarks>The only provider on the server, as in the host: <see cref="_provider"/> would answer
    /// every connect too, and its sends land after a test has cleared what it counts.</remarks>
    private LocalScreenDisplayProvider DrawingProvider(IServiceProvider? services = null)
    {
        _provider.Dispose();

        return new(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], _realBroker, _venues,
            services: services ?? new ServiceCollection()
                .AddSingleton(_upNext)
                .AddSingleton(_qrCodes)
                .AddSingleton(_breakMusic)
                .AddSingleton(_playback)
                .AddSingleton(_library)
                .AddSingleton(_streams)
                .AddSingleton(_timedLyrics)
                .BuildServiceProvider(),
            redrawSettle: Settle,
            time: _time);
    }

    private static IScreenConnection Connection(string screenId, string connectionId)
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns(screenId);
        connection.ConnectionId.Returns(connectionId);

        return connection;
    }

    private void RaiseConnected(IScreenConnection connection)
        => _screenServer.ScreenConnected += Raise.EventWith(
            _screenServer, new ScreenConnectionEventArgs { Connection = connection });

    private void RaiseDisconnected(IScreenConnection connection)
        => _screenServer.ScreenDisconnected += Raise.EventWith(
            _screenServer, new ScreenConnectionEventArgs { Connection = connection });

    [Fact]
    public void ConnectedDeviceId_IsNull_BeforeAnyScreenArrives()
        => Assert.Null(_provider.ConnectedDeviceId);

    [Fact]
    public void ConnectedDeviceId_NamesTheScreen_OnceItRegisters()
    {
        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.Equal("Screen 1", _provider.ConnectedDeviceId);
        Assert.True(Assert.Single(_provider.Devices).IsConnected);
    }

    [Fact]
    public void ConnectedDeviceId_IsNull_AfterTheScreenGoes()
    {
        var screen = Connection("Screen 1", "conn-a");
        RaiseConnected(screen);
        RaiseDisconnected(screen);

        Assert.Null(_provider.ConnectedDeviceId);
        Assert.False(Assert.Single(_provider.Devices).IsConnected);
    }

    [Fact]
    public void DisconnectWasRequested_IsFalse_BeforeAnyDisconnect()
        => Assert.False(_provider.DisconnectWasRequested);

    /// <summary>The Turn Off / switch-display path: DisconnectAsync is the one call both go
    /// through, so marking it there covers both without either caller knowing this exists.</summary>
    [Fact]
    public async Task DisconnectAsync_MarksTheLossThatFollowsAsRequested()
    {
        await _provider.DisconnectAsync();

        Assert.True(_provider.DisconnectWasRequested);
    }

    /// <summary>The shutdown path: Program.cs closes screens directly, bypassing DisconnectAsync
    /// for reliability, so it calls this instead to leave the same mark behind.</summary>
    [Fact]
    public void NotifyDisconnectRequested_AloneAlsoMarksIt()
    {
        _provider.NotifyDisconnectRequested();

        Assert.True(_provider.DisconnectWasRequested);
    }

    /// <summary>A fresh registration means the next loss, whenever it comes, is unexplained again.</summary>
    [Fact]
    public void OnScreenConnected_ClearsAnEarlierDisconnectRequest()
    {
        _provider.NotifyDisconnectRequested();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.False(_provider.DisconnectWasRequested);
    }

    /// <summary>A screen coming back under the same id is already tracked by the time its old
    /// connection's disconnect arrives; clearing on the id would take the live one down too.</summary>
    [Fact]
    public void AStaleDisconnect_DoesNotUnseatTheScreenThatReplacedIt()
    {
        RaiseConnected(Connection("Screen 1", "conn-old"));
        RaiseConnected(Connection("Screen 1", "conn-new"));

        RaiseDisconnected(Connection("Screen 1", "conn-old"));

        Assert.Equal("Screen 1", _provider.ConnectedDeviceId);
    }

    /// <summary>The deadlock this class was rewritten to avoid: the server raises its events while
    /// holding the lock a read back would wait on, and these two are read during a Blazor render.
    /// Blocking there kills the circuit outright, with nothing thrown to say why.</summary>
    [Fact]
    public void ReadingTheConnection_NeverAsksTheServer()
    {
        RaiseConnected(Connection("Screen 1", "conn-a"));
        _screenServer.ClearReceivedCalls();

        _ = _provider.ConnectedDeviceId;
        _ = _provider.Devices;

        Assert.Empty(_screenServer.ReceivedCalls());
    }

    [Fact]
    public void Name_SaysWhatItIs_AndTheDeviceSaysWhereItIs()
    {
        Assert.Equal("Local Display", _provider.Name);
        Assert.Equal("This computer", Assert.Single(_provider.Devices).Model);
    }

    /// <summary>A screen owns its own mixer, which is what lets a stop ride down.</summary>
    [Fact]
    public void TheScreen_DeclaresEverythingItCanDo()
    {
        var device = Assert.Single(_provider.Devices);

        Assert.True(device.SupportsAudio);
        Assert.True(device.SupportsVideo);
        Assert.True(device.SupportsFade);
    }

    [Fact]
    public void ToCommand_AStream_CarriesNoSongVolume_TheEncodeHasItAlready()
    {
        var command = LocalScreenDisplayProvider.ToCommand(
            new DisplayLoad { StreamUrl = "http://host/s.m3u8" }, songVolume: 150);

        Assert.Equal(100, command.SongVolume);
    }

    [Fact]
    public void ToCommand_Stems_CarryTheSongVolume_HeldToItsRange()
    {
        var load = new DisplayLoad { Stems = [new StemSource(0, AudioTrackRole.Music, "http://host/m.ogg", 100)] };

        Assert.Equal(150, LocalScreenDisplayProvider.ToCommand(load, songVolume: 150).SongVolume);
        Assert.Equal(200, LocalScreenDisplayProvider.ToCommand(load, songVolume: 900).SongVolume);
    }

    /// <summary>A screen mixes its own stems and draws its own words, so it wants neither baked in.</summary>
    [Fact]
    public void DescribeTarget_TakesTheStemsAndAsksForNoBurnedInWords()
    {
        IDisplayProvider provider = _provider;

        var target = provider.DescribeTarget();

        Assert.True(target.MixesStems);
        Assert.False(target.BurnLyrics);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DescribeTarget_FollowsWhatTheScreenDecodes(bool openCodecsOnly)
    {
        var screen = Connection("Screen 1", "conn-a");
        screen.Capabilities.Returns(new ScreenCapabilities { OpenCodecsOnly = openCodecsOnly });
        RaiseConnected(screen);

        Assert.Equal(openCodecsOnly, ((IDisplayProvider)_provider).DescribeTarget().OpenCodecsOnly);
    }

    [Fact]
    public void DescribeTarget_NoScreen_AssumesH264()
        => Assert.False(((IDisplayProvider)_provider).DescribeTarget().OpenCodecsOnly);

    /// <summary>There is nothing to find on this machine: the host opens the screen itself.</summary>
    [Fact]
    public void SearchesForDevices_IsFalse()
        => Assert.False(_provider.SearchesForDevices);

    /// <summary>One display at a time: a second screen is refused rather than replacing the first.</summary>
    [Fact]
    public async Task ConnectAsync_WhileADifferentScreenIsUp_IsRefusedWithoutLaunching()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker);
        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.False(await provider.ConnectAsync("Screen 2"));

        await launcher.DidNotReceive().LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        Assert.Equal("Screen 1", provider.ConnectedDeviceId);
    }

    [Fact]
    public async Task ConnectAsync_ToTheScreenAlreadyUp_SucceedsWithoutLaunching()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker);
        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await provider.ConnectAsync("Screen 1"));

        await launcher.DidNotReceive().LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartDiscoveryAsync_WhileAScreenIsUp_DoesNotLaunchASecond()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker);
        RaiseConnected(Connection("Screen 1", "conn-a"));

        await provider.StartDiscoveryAsync();

        await launcher.DidNotReceive().LaunchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConnectAsync_WithNoScreenUp_LaunchesTheLocalOne()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker);

        var connectTask = provider.ConnectAsync(LocalScreenDisplayProvider.LocalScreenId);

        await launcher.Received(1).LaunchAsync(LocalScreenDisplayProvider.LocalScreenId, Arg.Any<CancellationToken>());

        RaiseConnected(Connection(LocalScreenDisplayProvider.LocalScreenId, "conn-a"));

        Assert.True(await connectTask.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>The bug this closes: LaunchAsync returns as soon as the process starts, seconds
    /// before the screen registers back. Answering false the instant the launch call returns would
    /// report a connect that was about to succeed as a refusal.</summary>
    [Fact]
    public async Task ConnectAsync_WaitsForTheScreenToRegister_RatherThanReturningAsSoonAsItLaunches()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker);

        var connectTask = provider.ConnectAsync(LocalScreenDisplayProvider.LocalScreenId);

        // The process has started, but nothing has registered yet: the launch alone must not answer.
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(connectTask.IsCompleted);

        RaiseConnected(Connection(LocalScreenDisplayProvider.LocalScreenId, "conn-a"));

        Assert.True(await connectTask.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>A second press while the first launch is still registering must not leave the
    /// first caller waiting on an answer that never comes.</summary>
    [Fact]
    public async Task ConnectAsync_PressedAgainBeforeTheScreenRegisters_AnswersBothOnceItDoes()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker);

        var first = provider.ConnectAsync(LocalScreenDisplayProvider.LocalScreenId);
        var second = provider.ConnectAsync(LocalScreenDisplayProvider.LocalScreenId);

        RaiseConnected(Connection(LocalScreenDisplayProvider.LocalScreenId, "conn-a"));

        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await second.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>A launch that never registers — the exe missing, the screen crashing on start —
    /// must still resolve ConnectAsync rather than hanging it forever.</summary>
    [Fact]
    public async Task ConnectAsync_GivesUpIfTheScreenNeverRegisters()
    {
        var launcher = AvailableLauncher();
        var provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [launcher], _broker,
            registrationTimeout: TimeSpan.FromMilliseconds(50));

        var connected = await provider.ConnectAsync(LocalScreenDisplayProvider.LocalScreenId);

        Assert.False(connected);
    }

    // --- the session and the clock ---

    [Fact]
    public void SessionId_IsNull_BeforeAnyScreenArrives()
        => Assert.Null(_provider.SessionId);

    /// <summary>A screen that re-registers holds nothing, even under the same connection, so the
    /// host must see a new session and hand it the song again.</summary>
    [Fact]
    public void SessionId_IsNew_EachTimeAScreenRegisters()
    {
        RaiseConnected(Connection("Screen 1", "conn-a"));
        var first = _provider.SessionId;

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.NotNull(first);
        Assert.NotNull(_provider.SessionId);
        Assert.NotEqual(first, _provider.SessionId);
    }

    [Fact]
    public void SessionId_IsNull_AfterTheScreenGoes()
    {
        var screen = Connection("Screen 1", "conn-a");
        RaiseConnected(screen);
        RaiseDisconnected(screen);

        Assert.Null(_provider.SessionId);
    }

    [Fact]
    public void SessionId_SurvivesAStaleDisconnect()
    {
        RaiseConnected(Connection("Screen 1", "conn-old"));
        RaiseConnected(Connection("Screen 1", "conn-new"));
        var live = _provider.SessionId;

        RaiseDisconnected(Connection("Screen 1", "conn-old"));

        Assert.Equal(live, _provider.SessionId);
    }

    private void RaiseState(IScreenState state)
        => _screenServer.StateReceived += Raise.EventWith(
            _screenServer, new ScreenStateReceivedEventArgs { ScreenId = "Screen 1", State = state });

    /// <summary>The screen defines the song's clock, reported the way every display reports it.</summary>
    [Fact]
    public void AScreensSampledReport_IsRaisedAsThisDisplaysStatus()
    {
        var sampledAt = DateTime.UtcNow.AddMilliseconds(-300);
        object? from = null;
        DisplayPlaybackStatus? status = null;
        _provider.PlaybackStatusChanged += (sender, reported) => (from, status) = (sender, reported);

        RaiseState(new ScreenPlaybackState
        {
            StreamUrl = "http://host/s.m3u8",
            IsPlaying = true,
            Position = TimeSpan.FromSeconds(42),
            SampledAtUtc = sampledAt,
        });

        Assert.Same(_provider, from);
        Assert.NotNull(status);
        Assert.Equal(TimeSpan.FromSeconds(42), status.Position);
        Assert.True(status.IsPlaying);
        Assert.Equal(sampledAt, status.SampledAtUtc);
    }

    /// <summary>With no measured offset the report has no anchor, and would move the playhead by
    /// however long it spent in flight.</summary>
    [Fact]
    public void AnUnsampledReport_IsNotPassedOn()
    {
        var raised = 0;
        _provider.PlaybackStatusChanged += (_, _) => raised++;

        RaiseState(new ScreenPlaybackState
        {
            StreamUrl = "http://host/s.m3u8",
            IsPlaying = true,
            Position = TimeSpan.FromSeconds(42),
            SampledAtUtc = null,
        });

        Assert.Equal(0, raised);
    }

    private static ScreenPlaybackState SongReport(string? streamUrl, bool hasEnded = false, bool isHolding = false) => new()
    {
        StreamUrl = streamUrl,
        IsPlaying = !hasEnded,
        Position = TimeSpan.FromSeconds(hasEnded ? 180 : 0),
        SampledAtUtc = DateTime.UtcNow,
        HasEnded = hasEnded,
        IsHolding = isHolding,
    };

    [Fact]
    public async Task TheSongEnding_RaisesSongEnded_AndNotTheSongsClock()
    {
        await _provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });
        DisplayPlaybackStatus? ended = null;
        var clocked = 0;
        _provider.SongEnded += (_, status) => ended = status;
        _provider.PlaybackStatusChanged += (_, _) => clocked++;

        RaiseState(SongReport("http://host/s.m3u8", hasEnded: true));

        Assert.NotNull(ended);
        Assert.Equal(TimeSpan.FromSeconds(180), ended.Position);
        Assert.Equal(0, clocked);
    }

    /// <summary>A stems-only load has no stream, which the screen reports as empty.</summary>
    [Fact]
    public async Task TheSongEnding_OnAStemsOnlyLoad_RaisesSongEnded()
    {
        await _provider.LoadAsync(new DisplayLoad { StreamUrl = null });
        var ended = 0;
        _provider.SongEnded += (_, _) => ended++;

        RaiseState(SongReport(string.Empty, hasEnded: true));

        Assert.Equal(1, ended);
    }

    /// <summary>The old stream's end arriving after a rebuild loaded a new one is not this song's.</summary>
    [Fact]
    public async Task AnEndForAStreamNoLongerLoaded_IsDropped()
    {
        await _provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/new.m3u8" });
        var ended = 0;
        _provider.SongEnded += (_, _) => ended++;

        RaiseState(SongReport("http://host/old.m3u8", hasEnded: true));

        Assert.Equal(0, ended);
    }

    [Fact]
    public void AHoldingReport_RaisesHoldingBeforeSong_AndNotTheSongsClock()
    {
        var holding = 0;
        var clocked = 0;
        _provider.HoldingBeforeSong += (_, _) => holding++;
        _provider.PlaybackStatusChanged += (_, _) => clocked++;

        RaiseState(SongReport("http://host/s.m3u8", isHolding: true));

        Assert.Equal(1, holding);
        Assert.Equal(0, clocked);
    }

    /// <summary>The bed ending is the second channel's news; the song's clock must not see it.</summary>
    [Fact]
    public void TheBedEnding_RaisesBackgroundTrackEnded_AndNotTheSongsClock()
    {
        var ended = 0;
        var clocked = 0;
        _provider.BackgroundTrackEnded += (_, _) => ended++;
        _provider.PlaybackStatusChanged += (_, _) => clocked++;

        RaiseState(new ScreenBackgroundState { HasEnded = true });

        Assert.Equal(1, ended);
        Assert.Equal(0, clocked);
    }

    [Fact]
    public void TheBedStillPlaying_RaisesNothing()
    {
        var ended = 0;
        _provider.BackgroundTrackEnded += (_, _) => ended++;

        RaiseState(new ScreenBackgroundState { HasEnded = false });

        Assert.Equal(0, ended);
    }

    [Fact]
    public void Dispose_StopsPassingReportsOn()
    {
        var ended = 0;
        _provider.BackgroundTrackEnded += (_, _) => ended++;
        _provider.Dispose();

        RaiseState(new ScreenBackgroundState { HasEnded = true });

        Assert.Equal(0, ended);
    }

    // --- what the screen shows ---

    /// <summary>A screen joining mid-show has been sent nothing, so it is sent everything.</summary>
    [Fact]
    public async Task ScreenConnected_SendsTheWholeCurrentState()
    {
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>());
        Assert.True(await WaitForSentAsync<SetScreenStateCommand>());
        Assert.True(await _time.AdvanceUntilAsync(Settle, () => ScreenLayouts.Items.All(item => Components(item).Count > 0)));
        Assert.True(await WaitForSentAsync<SetVolumeCommand>(volume => volume.Volume == 1.0f));
        Assert.True(await WaitForSentAsync<SetBackgroundVolumeCommand>());
    }

    /// <summary>A message says only that something moved; the screen is sent what is true now.</summary>
    [Fact]
    public async Task ScreenConnected_SendsTheStateAsItIsNow_NotWhatWasLastSent()
    {
        using var provider = DrawingProvider();
        _realBroker.Announce(new UpNextChanged());
        Assert.True(await WaitForMarqueeAsync(marquee => marquee.Message == "Tonight"));

        _settings.MarqueeMessage = "Last call";
        _screenServer.ClearReceivedCalls();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForMarqueeAsync(marquee => marquee.Message == "Last call"));
        Assert.DoesNotContain(Marquees(), marquee => marquee.Message == "Tonight");
    }

    /// <summary>The dedupe in <c>SendOverlayAsync</c> compares the whole command as sent, so a
    /// field nothing else changed must still make it resend rather than being read as unchanged.</summary>
    [Fact]
    public async Task SelectedVenueChanged_OpacityOnlyEdit_StillResendsTheMarquee()
    {
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await WaitForMarqueeAsync());
        _time.Advance(Settle, steps: 2);
        _screenServer.ClearReceivedCalls();

        _settings.MarqueeBackgroundOpacity = 40;
        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForMarqueeAsync(marquee => marquee.BackgroundOpacityPercent == 40));
    }

    /// <summary>Same dedupe, for the divider's own color and shape.</summary>
    [Fact]
    public async Task SelectedVenueChanged_DividerColorOrShapeOnlyEdit_StillResendsTheMarquee()
    {
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await WaitForMarqueeAsync());
        _time.Advance(Settle, steps: 2);
        _screenServer.ClearReceivedCalls();

        _settings.MarqueeDividerColor = "#8888ff";
        _realBroker.Announce(new SelectedVenueChanged());
        Assert.True(await WaitForMarqueeAsync(marquee => marquee.DividerColor == "#8888ff"));
        _screenServer.ClearReceivedCalls();

        _settings.MarqueeDividerShape = MarqueeDividerShape.Star;
        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForMarqueeAsync(marquee => marquee.DividerGlyph == "★"));
    }

    /// <summary>Each component is its own overlay: one that has not changed is not sent again,
    /// though another carried by the same command type has.</summary>
    [Fact]
    public async Task WithAScreenUp_AnUnchangedComponent_IsNotSentAgain()
    {
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await _time.AdvanceUntilAsync(Settle, () => ScreenLayouts.Items.All(item => Components(item).Count > 0)));
        _time.Advance(Settle, steps: 2);
        _screenServer.ClearReceivedCalls();

        _settings.MarqueeMessage = "Last call";
        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForMarqueeAsync(marquee => marquee.Message == "Last call"));
        _time.Advance(Settle, steps: 2);

        Assert.Equal([ScreenItem.Marquee], Sent<SetScreenComponentCommand>().Select(command => command.Item));
    }

    /// <summary>The screen applies the moments: a venue hiding the band during a song still has it
    /// sent while one plays, and the layout says when it shows.</summary>
    [Fact]
    public async Task PerformanceUnderWay_HiddenDuringSongs_StillSendsTheMarquee_AndTheLayoutSaysWhen()
    {
        _settings.MarqueeHideDuringSong = true;
        _playback.CurrentPerformance.Returns(new Performance());
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForMarqueeAsync(marquee => marquee.Message == "Tonight"));
        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>(layout =>
            (layout.Items.Single(i => i.Item == ScreenItem.Marquee).Moments & ScreenMoments.Singing) == 0));
    }

    [Fact]
    public async Task PlaybackChanged_TellsTheScreenWhetherSomeoneIsSinging()
    {
        using var provider = DrawingProvider();
        _playback.CurrentPerformance.Returns(new Performance());

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<SetScreenStateCommand>(state => state.PerformanceUnderWay));
    }

    /// <summary>An ad plays with no performance behind it.</summary>
    [Fact]
    public async Task PlaybackChanged_AnAd_IsNoPerformance()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<SetScreenStateCommand>(state => !state.PerformanceUnderWay));
    }

    public static TheoryData<object, ScreenItem[], bool> WhatEachChangeRedraws() => new()
    {
        // message,                              components,                                                    layout
        { new SelectedVenueChanged(),            [.. ScreenLayouts.Items],                                      true  },
        { new ScreenLayoutDraftChanged(),        [.. ScreenLayouts.Items],                                      true  },
        { new UpNextChanged(),                   [ScreenItem.Marquee, ScreenItem.UpNext],                       false },

        // Who is next, and the marquee's {singers-count} and {songs-count}, reach the components through
        // UpNextChanged alone, which UpNextService announces after every queue and performance change.
        { new SingerQueueChanged(),              [],                                                            false },
        { new PerformancesChanged(),             [],                                                            false },
        { new PlaybackChanged(),                 [ScreenItem.GuestQrCode, ScreenItem.SongTitle, ScreenItem.SingerName], false },
        { new BreakMusicChanged(),               [ScreenItem.BreakMusicCard],                                   false },
        { new BreakMusicTrackChanged("Library"), [ScreenItem.BreakMusicCard],                                   false },
        { new QrCodeOfferChanged(),              [ScreenItem.GuestQrCode],                                      false },
    };

    /// <summary>Each component is resent on exactly what its source watches (plus a venue or layout
    /// change, which redraws all of them), and nothing else.</summary>
    [Theory]
    [MemberData(nameof(WhatEachChangeRedraws))]
    public async Task AChangeMessage_ResendsTheComponentsItDrives(object message, ScreenItem[] components, bool layout)
    {
        using var provider = DrawingProvider();

        _realBroker.Announce(message);

        foreach (var item in components)
            Assert.True(await WaitForComponentAsync(item), $"{item} was not sent");

        // One redraw sends its components in turn, so the ones it owed are in by now; more windows
        // let a stray one that was never owed show itself.
        _time.Advance(Settle, steps: 2);

        Assert.Equal(
            components.Order(),
            Sent<SetScreenComponentCommand>().Select(command => command.Item).Distinct().Order());
        Assert.Equal(layout, Sent<SetScreenLayoutCommand>().Any());
    }

    /// <summary>The mixer in the room sets the level, so the screen always plays at full.</summary>
    [Fact]
    public async Task ScreenConnected_SendsFullVolume()
    {
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<SetVolumeCommand>(volume => volume.Volume == 1.0f));
        Assert.True(await WaitForSentAsync<SetBackgroundVolumeCommand>(volume => volume.Volume == 1.0f));
    }

    [Fact]
    public async Task SelectedVenueChanged_WithAScreenUp_SendsNoVolume()
    {
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await WaitForSentAsync<SetBackgroundVolumeCommand>());
        _settings.MarqueeMessage = "Last call";
        _screenServer.ClearReceivedCalls();

        _realBroker.Announce(new SelectedVenueChanged());
        Assert.True(await WaitForMarqueeAsync(marquee => marquee.Message == "Last call"));

        Assert.Empty(Sent<SetVolumeCommand>());
        Assert.Empty(Sent<SetBackgroundVolumeCommand>());
    }

    [Fact]
    public async Task NextSingerAnnounced_DrawsThatCard()
    {
        using var provider = DrawingProvider();

        await _realBroker.PublishAsync(new NextSingerAnnounced(new NextSingerCard { Singer = "Ada", Song = "Today", Artist = "Pogues" }));

        var drawn = Assert.Single(Sent<ShowNextSingerCommand>());
        Assert.Equal(("Ada", "Today", "Pogues"), (drawn.Singer, drawn.Song, drawn.Artist));
    }

    /// <summary>One component that cannot be read must not keep the rest off a screen that just joined.</summary>
    [Fact]
    public async Task ScreenConnected_AComponentThatThrows_DoesNotKeepTheOthersOff()
    {
        _upNext.ReadAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<IReadOnlyList<UpNextEntry>>(_ => throw new InvalidOperationException("no queue"));
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>());
        Assert.True(await WaitForComponentAsync(ScreenItem.GuestQrCode));
        Assert.True(await WaitForComponentAsync(ScreenItem.BreakMusicCard));
        Assert.True(await WaitForComponentAsync(ScreenItem.VenueLogo));
        Assert.Empty(Components(ScreenItem.Marquee));
    }

    /// <summary>Disposing must release the broker, or a rebuilt provider leaves the old one drawing.</summary>
    [Fact]
    public async Task Dispose_StopsRedrawing()
    {
        var provider = DrawingProvider();
        provider.Dispose();

        _realBroker.Announce(new UpNextChanged());
        _realBroker.Announce(new PlaybackChanged());
        _time.Advance(Settle, steps: 2);

        Assert.Empty(Sent<SetScreenComponentCommand>());
        Assert.Empty(Sent<SetScreenStateCommand>());
    }

    /// <summary>Through the real code service: a venue moving its code reaches the screen as layout,
    /// and the code itself still rides with it.</summary>
    [Fact]
    public async Task SelectedVenueChanged_RedrawsWhereTheCodeSits()
    {
        var venue = new Venue.VenueSettings { QrCodeSource = "example" };
        _venues.ReadSelectedVenueAsync().Returns(_ => new Venue { Name = "The Bar", Settings = venue });

        var services = new ServiceCollection()
            .AddSingleton(_venues)
            .AddSingleton(Substitute.For<IPlaybackService>())
            .AddSingleton<IMessageBroker>(_realBroker)
            .AddSingleton<IQrCodeService>(sp => new QrCodeService(
                NullLogger<QrCodeService>.Instance, _venues, sp, _realBroker))
            .AddSingleton<IQrCodeOfferService>(sp => sp.GetRequiredService<IQrCodeService>())
            .BuildServiceProvider();

        using var provider = DrawingProvider(services);
        await services.GetRequiredService<IQrCodeService>().RegisterAsync(new QrCodeRegistration
        {
            OwnerId = "example",
            Payload = "https://example.test/",
            Caption = "example",
        });
        Assert.True(await WaitForComponentAsync<QrCodeContent>(ScreenItem.GuestQrCode));
        _screenServer.ClearReceivedCalls();

        venue.QrCodeCorner = OverlayCorner.TopLeft;
        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>(
            layout => LayoutOf(layout).CornerOf(ScreenItem.GuestQrCode) == OverlayCorner.TopLeft));
        Assert.True(await WaitForComponentAsync<QrCodeContent>(ScreenItem.GuestQrCode, code => code.Caption == "example"));
    }

    // --- the QR code ---

    private static QrCodeOffer Offer(string payload = "https://example.test/join", string? caption = "Scan me") => new()
    {
        Payload = payload,
        Caption = caption,
    };

    /// <summary>The code the screen was last sent, or null when it was sent nothing to show.</summary>
    private async Task<QrCodeContent?> DrawnCodeAsync(QrCodeOffer? offer)
    {
        _qrCodes.ReadOfferAsync(Arg.Any<CancellationToken>()).Returns(offer);
        var before = Components(ScreenItem.GuestQrCode).Count;

        await _realBroker.PublishAsync(new QrCodeOfferChanged());

        Assert.True(await _time.AdvanceUntilAsync(Settle, () => Components(ScreenItem.GuestQrCode).Count > before));
        return (QrCodeContent?)Components(ScreenItem.GuestQrCode).Last().Content;
    }

    /// <summary>Sent even with nothing offered: it is the whole state, and clears a code left up.</summary>
    [Fact]
    public async Task NoOffer_SendsNothingToShow()
    {
        using var provider = DrawingProvider();

        Assert.Null(await DrawnCodeAsync(null));
        Assert.Single(Components(ScreenItem.GuestQrCode));
    }

    [Fact]
    public async Task AnOffer_CarriesItsCaption()
    {
        using var provider = DrawingProvider();

        Assert.Equal("Scan me", (await DrawnCodeAsync(Offer()))?.Caption);
    }

    /// <summary>A venue that has never been asked still gets a margin a phone can read.</summary>
    [Fact]
    public async Task AnOfferWithNoSafeZone_TakesOneModule()
    {
        using var provider = DrawingProvider();

        Assert.Equal(1, Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer())).SafeZone);
    }

    [Fact]
    public async Task AnOfferWithASafeZone_KeepsIt()
    {
        using var provider = DrawingProvider();

        Assert.Equal(4, Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer() with { SafeZone = 4 })).SafeZone);
    }

    /// <summary>The layout leaving the code off sends nothing to show, whatever is offered.</summary>
    [Fact]
    public async Task AnOffer_TheLayoutLeavingTheCodeOff_SendsNothingToShow()
    {
        _settings.ScreenLayout = new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Bottom, Moments = ScreenMoments.All }],
        };
        using var provider = DrawingProvider();

        Assert.Null(await DrawnCodeAsync(Offer()));
    }

    /// <summary>SVG, not pixels: in a badge a few centimetres across, module edges decide whether a phone reads it.</summary>
    [Fact]
    public async Task AnOffer_IsDrawnAsAVector()
    {
        using var provider = DrawingProvider();

        var code = Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer()));

        Assert.StartsWith("data:image/svg+xml;base64,", code.ImageUrl);
        Assert.Contains("<svg", Decode(code.ImageUrl), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The picture carries no quiet zone, so module count is what is actually drawn.</summary>
    [Fact]
    public async Task TheModuleCount_IsWhatTheImageDraws()
    {
        using var provider = DrawingProvider();

        var code = Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer()));
        var svg = Decode(code.ImageUrl);

        // One unit per module, so the SVG's declared size is the module count.
        Assert.Contains($"width=\"{code.Modules}\"", svg);
        Assert.Contains($"height=\"{code.Modules}\"", svg);

        // 21 modules is the smallest a QR can be, before its four-module quiet zone.
        Assert.True(code.Modules >= 21, $"Expected a real module count, got {code.Modules}");
    }

    /// <summary>A longer payload needs more modules, the reason the count is sent at all.</summary>
    [Fact]
    public async Task ALongerPayload_NeedsMoreModules()
    {
        using var provider = DrawingProvider();

        var shortCode = Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer("https://k.test/a")));
        var longCode = Assert.IsType<QrCodeContent>(await DrawnCodeAsync(
            Offer("https://app.example.com/remote/join?channel=" + new string('x', 180))));

        Assert.True(longCode.Modules > shortCode.Modules);
    }

    [Fact]
    public async Task TheSamePayloadTwice_DrawsTheSameCode()
    {
        using var provider = DrawingProvider();

        var first = Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer("https://k.test/same")));
        var second = Assert.IsType<QrCodeContent>(await DrawnCodeAsync(Offer("https://k.test/same", caption: "Again")));

        Assert.Equal(first.ImageUrl, second.ImageUrl);
    }

    private static string Decode(string dataUri)
        => System.Text.Encoding.UTF8.GetString(
            Convert.FromBase64String(dataUri["data:image/svg+xml;base64,".Length..]));

    // --- the break music card ---

    private void ArrangeBreakMusic(
        bool enabled = true,
        BreakMusicState state = BreakMusicState.Playing,
        string? title = "Free Fallin'",
        string artist = "Tom Petty",
        OverlayCorner? corner = null,
        double offset = 0)
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings
            {
                BreakMusicCardEnabled = enabled,
                BreakMusicCardCorner = corner,
                QrCodeOffset = offset,
            },
        });

        _breakMusic.State.Returns(state);
        _breakMusic.CurrentTrack.Returns(title is null ? null : new BreakMusicTrack { Title = title, Artist = artist });
    }

    private async Task<BreakMusicCardContent?> DrawnCardAsync()
    {
        using var provider = DrawingProvider();

        _realBroker.Announce(new BreakMusicChanged());

        Assert.True(await WaitForComponentAsync(ScreenItem.BreakMusicCard));
        return (BreakMusicCardContent?)Assert.Single(Components(ScreenItem.BreakMusicCard)).Content;
    }

    /// <summary>The layout the venue's settings send, read back as a layout.</summary>
    private async Task<ScreenLayout> DrawnLayoutAsync()
    {
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>());
        return LayoutOf(Sent<SetScreenLayoutCommand>().Last());
    }

    [Fact]
    public async Task BreakMusicCard_Playing_NamesTheTrackAndTheArtist()
    {
        ArrangeBreakMusic();

        var card = Assert.IsType<BreakMusicCardContent>(await DrawnCardAsync());

        Assert.Equal("Free Fallin'", card.Title);
        Assert.Equal("Tom Petty", card.Artist);
    }

    /// <summary>Every state where the room hears something else takes the card down: a paused
    /// host meant it, and Suspended is break music standing aside for a singer.</summary>
    [Theory]
    [InlineData(BreakMusicState.Paused)]
    [InlineData(BreakMusicState.Suspended)]
    [InlineData(BreakMusicState.Stopped)]
    public async Task BreakMusicCard_NotPlaying_SaysNothing(BreakMusicState state)
    {
        ArrangeBreakMusic(state: state);

        Assert.Null(await DrawnCardAsync());
    }

    /// <summary>The venue's choice beats whatever is playing.</summary>
    [Fact]
    public async Task BreakMusicCard_VenueTurnedItOff_SaysNothingWhilePlaying()
    {
        ArrangeBreakMusic(enabled: false);

        Assert.Null(await DrawnCardAsync());
    }

    /// <summary>Off for a venue never asked, so the missing setting needed no backfill.</summary>
    [Fact]
    public async Task BreakMusicCard_VenueNeverAsked_SaysNothingWhilePlaying()
    {
        ArrangeBreakMusic();
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = new Venue.VenueSettings() });

        Assert.Null(await DrawnCardAsync());
    }

    /// <summary>No venue is nobody to have asked, so it is the same answer rather than a default.</summary>
    [Fact]
    public async Task BreakMusicCard_NoVenueSelected_SaysNothing()
    {
        ArrangeBreakMusic();
        _venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Assert.Null(await DrawnCardAsync());
    }

    /// <summary>A provider driving another app need not report an artist.</summary>
    [Fact]
    public async Task BreakMusicCard_NoArtistReported_NamesTheTrackAlone()
    {
        ArrangeBreakMusic(artist: "");

        var card = Assert.IsType<BreakMusicCardContent>(await DrawnCardAsync());

        Assert.Null(card.Artist);
    }

    /// <summary>A provider with nothing to say has nothing worth a place on the picture.</summary>
    [Fact]
    public async Task BreakMusicCard_NoTitleReported_SaysNothing()
    {
        ArrangeBreakMusic(title: "");

        Assert.Null(await DrawnCardAsync());
    }

    /// <summary>Away from the code's own default, so the two do not share a corner uninvited.</summary>
    [Fact]
    public async Task BreakMusicCard_VenueNeverChoseACorner_SitsBottomLeft()
    {
        ArrangeBreakMusic();

        Assert.Equal(OverlayCorner.BottomLeft, (await DrawnLayoutAsync()).CornerOf(ScreenItem.BreakMusicCard));
    }

    [Fact]
    public async Task BreakMusicCard_VenueChoseACorner_SitsThere()
    {
        ArrangeBreakMusic(corner: OverlayCorner.TopRight);

        Assert.Equal(OverlayCorner.TopRight, (await DrawnLayoutAsync()).CornerOf(ScreenItem.BreakMusicCard));
    }

    /// <summary>A venue that set only the older single margin has it on every edge.</summary>
    [Fact]
    public async Task TheVenueSetAnInset_IsEveryEdgesMargin()
    {
        ArrangeBreakMusic(offset: 6.5);
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>(layout =>
            new[] { layout.MarginTop, layout.MarginBottom, layout.MarginLeft, layout.MarginRight }.All(m => Math.Abs(m - 6.5) < 0.001)));
    }

    [Fact]
    public async Task TheVenueNeverSetAnInset_IsFlush()
    {
        ArrangeBreakMusic(offset: 0);
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>(layout =>
            new[] { layout.MarginTop, layout.MarginBottom, layout.MarginLeft, layout.MarginRight }.All(m => m == 0)));
    }

    /// <summary>ExtraLarge is the step appended after Large, and must reach the screen unmapped to
    /// anything smaller.</summary>
    [Fact]
    public async Task ACodeAtExtraLarge_IsLaidOutAtExtraLarge()
    {
        _settings.QrCodeSize = QrCodeSize.ExtraLarge;

        var layout = await DrawnLayoutAsync();

        Assert.Equal(ScreenItemSize.ExtraLarge, layout.Find(ScreenItem.GuestQrCode).Size);
    }

    // --- the picture ---

    private static readonly PlaybackProgram.AdStill Still = new("http://host/media/image/ad", ImageScaling.Fill);

    private static PlaybackProgram.Playing Song() => new(new Media { Title = "Africa", FilePath = "/africa.mp4" }, new Performance());

    [Fact]
    public async Task PlaybackChanged_ToAStill_ShowsItWithItsScaling()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<ShowImageCommand>(
            image => image.Url == Still.ImageUrl && image.Scaling == ImageScaling.Fill));
    }

    /// <summary>The screen puts the venue's picture back after a song, never an ad's still the song
    /// was loaded over, so it is told which is which.</summary>
    [Fact]
    public async Task PlaybackChanged_ToAStill_SaysItIsAnAd()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.Url == Still.ImageUrl && image.IsAd));
    }

    /// <summary>PlaybackChanged is also a seek or a pause; the picture moves only with the program.</summary>
    [Fact]
    public async Task PlaybackChanged_ProgramUnmoved_RedrawsNothing()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);
        _realBroker.Announce(new PlaybackChanged());
        Assert.True(await WaitForSentAsync<ShowImageCommand>());
        _screenServer.ClearReceivedCalls();

        _realBroker.Announce(new PlaybackChanged());
        Assert.True(await WaitForComponentAsync(ScreenItem.SingerName));
        _time.Advance(Settle, steps: 2);

        Assert.Empty(Sent<ShowImageCommand>());
    }

    /// <summary>Hidden for the song, not dropped: the screen puts the venue's picture back itself when
    /// a stop's fade ends, before the host's copy arrives.</summary>
    [Fact]
    public async Task PlaybackChanged_ToASong_TakesThePictureDownForTheSong()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Song());

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<HideImageCommand>(hide => hide.ForSong));
    }

    /// <summary>The same picture cards two rooms of different shapes; the venue's scaling wins.</summary>
    [Fact]
    public async Task PlaybackChanged_ToIdle_PutsUpTheVenuesCard()
    {
        var card = Branding(venueScaling: ImageScaling.Stretch);
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Song());
        _realBroker.Announce(new PlaybackChanged());
        Assert.True(await WaitForSentAsync<HideImageCommand>());

        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<ShowImageCommand>(
            image => image.Url.Contains(card.ToString()) && image.Scaling == ImageScaling.Stretch && !image.IsAd));
    }

    [Fact]
    public async Task PlaybackChanged_ToIdle_WithNoCard_ClearsThePicture()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);
        _realBroker.Announce(new PlaybackChanged());
        Assert.True(await WaitForSentAsync<ShowImageCommand>());

        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<HideImageCommand>(hide => !hide.ForSong));
    }

    /// <summary>A branding row pointing at a song would reach the screen as a URL serving nothing.</summary>
    [Fact]
    public async Task TheVenuesCard_NotAnImage_ClearsThePictureInstead()
    {
        Branding(format: "MP4");
        using var provider = DrawingProvider();

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<HideImageCommand>());
        Assert.Empty(Sent<ShowImageCommand>());
    }

    /// <summary>An edit to the venue's card shows now, not at the next transition.</summary>
    [Fact]
    public async Task SelectedVenueChanged_WhileIdle_RedrawsTheCard()
    {
        using var provider = DrawingProvider();
        _realBroker.Announce(new PlaybackChanged());
        Assert.True(await WaitForSentAsync<HideImageCommand>());

        var card = Branding();
        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.Url.Contains(card.ToString())));
    }

    /// <summary>A card over a singer is worse than a stale one.</summary>
    [Fact]
    public async Task SelectedVenueChanged_WhileASongIsOn_LeavesThePictureAlone()
    {
        Branding();
        _playback.CurrentProgram.Returns(Song());
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());
        Assert.True(await WaitForComponentAsync(ScreenItem.VenueLogo));
        _time.Advance(Settle, steps: 2);

        Assert.Empty(Sent<ShowImageCommand>());
        Assert.Empty(Sent<HideImageCommand>());
    }

    /// <summary>A joiner is drawn what is up now, however recently the provider last sent it.</summary>
    [Fact]
    public async Task ScreenConnected_RedrawsTheStillAlreadySent()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);
        _realBroker.Announce(new PlaybackChanged());
        Assert.True(await WaitForSentAsync<ShowImageCommand>());
        _screenServer.ClearReceivedCalls();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.Url == Still.ImageUrl));
    }

    /// <summary>A page that reloaded mid-ad has never seen the venue's card, so the ad's end (a stop,
    /// which puts the venue's picture back on the page) left the "KHost" placeholder up until the
    /// host's own card landed. The joiner is handed the card first, behind the ad's still.</summary>
    [Fact]
    public async Task ScreenConnected_MidAdStill_SendsTheVenuesCardAheadOfTheAd()
    {
        var card = Branding();
        _playback.CurrentProgram.Returns(Still);
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.IsAd));
        Assert.Collection(Sent<ShowImageCommand>(),
            venue => Assert.True(venue.Url.Contains(card.ToString()) && !venue.IsAd),
            ad => Assert.True(ad.Url == Still.ImageUrl && ad.IsAd));
        Assert.Empty(Sent<HideImageCommand>());
    }

    /// <summary>With no card, a fresh page already holds none, so the ad alone is sent: a hide first
    /// would put the placeholder up under a page still drawing the ad.</summary>
    [Fact]
    public async Task ScreenConnected_MidAdStill_NoVenueCard_SendsOnlyTheAd()
    {
        _playback.CurrentProgram.Returns(Still);
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.IsAd));
        Assert.Single(Sent<ShowImageCommand>());
        Assert.Empty(Sent<HideImageCommand>());
    }

    /// <summary>A screen that was there when the ad went up already holds the card.</summary>
    [Fact]
    public async Task PlaybackChanged_ToAStill_SendsOnlyTheAd()
    {
        Branding();
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Still);

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.IsAd));
        Assert.Single(Sent<ShowImageCommand>());
    }

    [Fact]
    public async Task ScreenConnected_WhileIdle_PutsUpTheVenuesCard()
    {
        var card = Branding();
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.Url.Contains(card.ToString())));
    }

    /// <summary>A joiner mid-song shows nothing until the song reloads onto it.</summary>
    [Fact]
    public async Task ScreenConnected_DuringASong_SendsNoPicture()
    {
        _playback.CurrentProgram.Returns(Song());
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await WaitForComponentAsync(ScreenItem.VenueLogo));

        Assert.Empty(Sent<HideImageCommand>());
        Assert.Empty(Sent<ShowImageCommand>());
    }

    /// <summary>A screen joining as the song loads still has the card taken down by the load.</summary>
    [Fact]
    public async Task LoadAsync_AfterAJoinDuringTheSong_TakesTheCardDown()
    {
        _playback.CurrentProgram.Returns(Song());
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await WaitForComponentAsync(ScreenItem.VenueLogo));

        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });

        Assert.Single(Sent<HideImageCommand>());
    }

    /// <summary>One connect is one redraw: no other provider answers it on the same server.</summary>
    [Fact]
    public async Task DrawingProvider_ScreenConnected_SendsTheVolumeOnce()
    {
        using var provider = DrawingProvider();

        RaiseConnected(Connection("Screen 1", "conn-a"));
        Assert.True(await WaitForComponentAsync(ScreenItem.VenueLogo));
        _time.Advance(Settle, steps: 2);

        Assert.Single(Sent<SetVolumeCommand>());
    }

    // --- the host's calls, as the screen's own commands ---

    /// <summary>Every field the screen keeps its clock and its mixer by; one dropped here plays the
    /// song but reports positions against the wrong zero or rate.</summary>
    [Fact]
    public async Task LoadAsync_HandsTheScreenEverythingTheHostLoaded()
    {
        StemSource[] stems = [new(0, AudioTrackRole.Music, "http://host/m.ogg", 100), new(1, AudioTrackRole.Lead, "http://host/l.ogg", 30)];

        await _provider.LoadAsync(new DisplayLoad
        {
            StreamUrl = "http://host/s.m3u8",
            StartOffset = TimeSpan.FromSeconds(42),
            Tempo = -20,
            Stems = stems,
        });

        var load = Assert.Single(Sent<LoadMediaCommand>());
        Assert.Equal("http://host/s.m3u8", load.StreamUrl);
        Assert.Equal(TimeSpan.FromSeconds(42), load.StreamStartOffset);
        Assert.Equal(-20, load.Tempo);
        Assert.Equal(stems, load.Stems);
    }

    /// <summary>A key change, a play during a stop's fade and a screen rejoining reopen the same
    /// program; the screen leaves the "Up next" card up for those and takes it down for a new song.</summary>
    [Fact]
    public async Task LoadAsync_TheSameProgramAgain_IsSentAsAReload()
    {
        var song = Song();
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });
        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s-plus-one.m3u8", StartOffset = TimeSpan.FromSeconds(60) });
        _playback.CurrentProgram.Returns(Song());
        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/next.m3u8" });

        Assert.Equal([false, true, false], Sent<LoadMediaCommand>().Select(load => load.Reload));
    }

    /// <summary>Block graphics are scaled unsmoothed on the screen; a video must never be.</summary>
    [Theory]
    [InlineData("/songs/africa.cdg", true)]
    [InlineData("/songs/AFRICA.CDG", true)]
    [InlineData("/songs/africa.zip", true)]
    [InlineData("/songs/africa.mp4", false)]
    public async Task LoadAsync_TellsTheScreenWhetherThePictureIsGraphicsOnly(string path, bool graphicsOnly)
    {
        _playback.CurrentProgram.Returns(new PlaybackProgram.Playing(new Media { Title = "Africa", FilePath = path }, new Performance()));

        await DrawingProvider().LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });

        Assert.Equal(graphicsOnly, Assert.Single(Sent<LoadMediaCommand>()).IsGraphicsOnly);
    }

    [Fact]
    public async Task LoadAsync_WithNothingPlaying_IsNotGraphicsOnly()
    {
        await DrawingProvider().LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });

        Assert.False(Assert.Single(Sent<LoadMediaCommand>()).IsGraphicsOnly);
    }

    /// <summary>Stems alone: nothing was encoded, and the screen must not be handed a stream name.</summary>
    [Fact]
    public async Task LoadAsync_StemsOnly_SendsNoStream()
    {
        await _provider.LoadAsync(new DisplayLoad { Stems = [new(0, AudioTrackRole.Music, "http://host/m.ogg", 100)] });

        Assert.Null(Assert.Single(Sent<LoadMediaCommand>()).StreamUrl);
    }

    [Fact]
    public async Task SetStemVolumeAsync_RidesTheLevelOnTheScreen()
    {
        var taken = await _provider.SetStemVolumeAsync(new StemLevel { Role = AudioTrackRole.Backing, Volume = 35 });

        Assert.True(taken);
        var level = Assert.Single(Sent<SetStemVolumeCommand>());
        Assert.Equal((AudioTrackRole.Backing, 35), (level.Role, level.Volume));
    }

    [Fact]
    public async Task SetStemVolumeAsync_NamesTheSingerWhoseLeadMoves()
    {
        await _provider.SetStemVolumeAsync(new StemLevel { Role = AudioTrackRole.Lead, Voice = "♂", Volume = 20 });

        var level = Assert.Single(Sent<SetStemVolumeCommand>());
        Assert.Equal((AudioTrackRole.Lead, "♂", 20), (level.Role, level.Voice, level.Volume));
    }

    /// <summary>A send that never landed is a level the room never heard; saying so has the host
    /// carry it in a rebuilt stream instead.</summary>
    [Fact]
    public async Task SetStemVolumeAsync_TheSendFails_SaysItWasNotTaken()
    {
        _screenServer.BroadcastCommandAsync(Arg.Any<IScreenCommand>()).Returns(_ => throw new InvalidOperationException("gone"));

        Assert.False(await _provider.SetStemVolumeAsync(new StemLevel { Role = AudioTrackRole.Lead, Volume = 10 }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadBackgroundAsync_HandsTheScreenTheBed(bool autoPlay)
    {
        await _provider.LoadBackgroundAsync(new BackgroundLoad { StreamUrl = "http://host/bed.m3u8", AutoPlay = autoPlay });

        var bed = Assert.Single(Sent<LoadBackgroundCommand>());
        Assert.Equal(("http://host/bed.m3u8", autoPlay), (bed.StreamUrl, bed.AutoPlay));
    }

    /// <summary>Break music starting rises over the fade asked for, rather than arriving at full.</summary>
    [Fact]
    public async Task LoadBackgroundAsync_WithAFadeIn_HandsTheScreenTheFade()
    {
        IFadesInBackground screens = _provider;
        await screens.LoadBackgroundAsync(new BackgroundLoad { StreamUrl = "http://host/bed.m3u8" }, TimeSpan.FromSeconds(2));

        var bed = Assert.Single(Sent<LoadBackgroundCommand>());
        Assert.Equal(TimeSpan.FromSeconds(2), bed.FadeIn);
    }

    [Fact]
    public async Task LoadBackgroundAsync_ThroughTheContract_StartsWithNoFade()
    {
        await _provider.LoadBackgroundAsync(new BackgroundLoad { StreamUrl = "http://host/bed.m3u8" });

        Assert.Null(Assert.Single(Sent<LoadBackgroundCommand>()).FadeIn);
    }

    /// <summary>Break music kept running under a singer goes silent over the fade asked for.</summary>
    [Fact]
    public async Task MuteBackgroundAsync_HandsTheScreenTheSilenceAndItsFade()
    {
        IMutesBackground screens = _provider;
        await screens.MuteBackgroundAsync(true, TimeSpan.FromSeconds(2));
        await screens.MuteBackgroundAsync(false, TimeSpan.FromSeconds(3));

        var sent = Sent<MuteBackgroundCommand>().Select(c => (c.Muted, c.Fade)).ToList();
        Assert.Equal([(true, TimeSpan.FromSeconds(2)), (false, TimeSpan.FromSeconds(3))], sent);
    }

    /// <summary>The card comes down ahead of the song's first frame, not after it.</summary>
    [Fact]
    public async Task LoadAsync_ANewProgram_TakesThePictureDownBeforeTheLoad()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Song());

        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });

        var sent = _screenServer.ReceivedCalls().Select(call => call.GetArguments()[0]).ToList();
        Assert.True(sent.FindIndex(c => c is HideImageCommand) is >= 0 and var hide
            && hide < sent.FindIndex(c => c is LoadMediaCommand));
    }

    /// <summary>Black behind the words: the venue's card is for idle.</summary>
    [Fact]
    public async Task LoadAsync_ATimedLyricSongWithNoPicture_PutsNothingBehindTheWords()
    {
        Branding();
        var song = new PlaybackProgram.Playing(new Media { Title = "Africa", FilePath = "/songs/africa.song" }, new Performance());
        WordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(new DisplayLoad { Stems = [new(0, AudioTrackRole.Music, "http://host/m.ogg", 100)] });

        Assert.Single(Sent<HideImageCommand>());
        Assert.Empty(Sent<ShowImageCommand>());
        Assert.Null(Assert.Single(Sent<LoadMediaCommand>()).StreamUrl);
    }

    /// <summary>A rebuild at a new key reloads the same program; the picture is already right.</summary>
    [Fact]
    public async Task LoadAsync_TheSameProgramAgain_LeavesThePictureAlone()
    {
        using var provider = DrawingProvider();
        _playback.CurrentProgram.Returns(Song());
        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s.m3u8" });
        _screenServer.ClearReceivedCalls();

        await provider.LoadAsync(new DisplayLoad { StreamUrl = "http://host/s2.m3u8" });

        Assert.Empty(Sent<HideImageCommand>());
        Assert.Single(Sent<LoadMediaCommand>());
    }

    // --- the words ---

    private static readonly DisplayLoad ALoad = new() { StreamUrl = "http://host/s.m3u8" };

    private TimedLyrics WordsFor(PlaybackProgram.Playing song)
    {
        var words = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) };
        _timedLyrics.GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>()).Returns(words);
        return words;
    }

    // --- the short version (Beta: short mode) ---

    private static readonly ShortPlan TenToForty_SixtyOn = new()
    {
        RulesVersion = 1,
        AudioHash = "x",
        DurationSeconds = 100,
        Intro = new ShortIntro(10),
        Cuts = [new ShortCut(40, 60, 0.9, 0)],
    };

    private (LocalScreenDisplayProvider Provider, ShortPlayback Short, PlaybackProgram.Playing Song) ShortSong()
    {
        var song = Song();
        var words = new TimedLyrics
        {
            DurationSeconds = 100,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages = [new LyricPage { ShowFromSeconds = 62, ShowUntilSeconds = 70, Lines = [new LyricLine { Syllables = [new LyricSyllable(64, 65, "la")] }] }],
        };
        _timedLyrics.GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>()).Returns(words);
        _playback.CurrentProgram.Returns(song);

        var shortPlayback = new ShortPlayback(_realBroker);
        var provider = DrawingProvider(new ServiceCollection()
            .AddSingleton(_upNext).AddSingleton(_qrCodes).AddSingleton(_breakMusic).AddSingleton(_playback)
            .AddSingleton(_library).AddSingleton(_streams).AddSingleton(_timedLyrics)
            .AddSingleton<IShortPlayback>(shortPlayback)
            .BuildServiceProvider());

        return (provider, shortPlayback, song);
    }

    [Fact]
    public async Task LoadAsync_AShortSong_SendsItsPiecesWithTheLoad()
    {
        var (provider, shortPlayback, song) = ShortSong();
        using var _ = provider;
        shortPlayback.Set(song.Media.Id, TenToForty_SixtyOn.Timeline());

        await provider.LoadAsync(new DisplayLoad { Stems = [new StemSource(1, AudioTrackRole.Music, "http://host/ins.ogg", 100)] });

        Assert.Equal([new ShortPiece(10, 40), new ShortPiece(60, 100)], Assert.Single(Sent<LoadMediaCommand>()).ShortPieces);
    }

    [Fact]
    public async Task LoadAsync_AShortSong_SendsItsWordsOnShortTime()
    {
        var (provider, shortPlayback, song) = ShortSong();
        using var _ = provider;
        shortPlayback.Set(song.Media.Id, TenToForty_SixtyOn.Timeline());

        await provider.LoadAsync(ALoad);

        var words = Assert.Single(Sent<SetTimedLyricsCommand>()).Lyrics!;
        Assert.Equal(70, words.DurationSeconds);
        Assert.Equal(34, words.Pages[0].Lines[0].Syllables[0].StartSeconds, 6);   // song 64 → short 34
    }

    /// <summary>The lyric bar runs on the short clock too, so it reaches its end with the song.</summary>
    [Fact]
    public async Task LoadAsync_AShortSong_SendsALyricBarAsLongAsWhatPlays()
    {
        _settings.LyricProgress = LyricProgress.Bars;
        _settings.ScreenLayout = new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.LyricProgress, Slot = ScreenSlot.Bottom, Size = ScreenItemSize.Small, Moments = ScreenMoments.Singing }],
        };
        var (provider, shortPlayback, song) = ShortSong();
        using var _ = provider;
        song.Media.Duration = TimeSpan.FromSeconds(100);
        shortPlayback.Set(song.Media.Id, TenToForty_SixtyOn.Timeline());

        await provider.LoadAsync(ALoad);

        Assert.Equal(70, Assert.Single(Sent<SetTimedLyricsCommand>()).Progress!.DurationSeconds);
    }

    [Fact]
    public async Task LoadAsync_ASongInFull_SendsNoPiecesAndTheWordsAsWritten()
    {
        var (provider, _, _) = ShortSong();
        using var __ = provider;

        await provider.LoadAsync(ALoad);

        Assert.Null(Assert.Single(Sent<LoadMediaCommand>()).ShortPieces);
        Assert.Equal(64, Assert.Single(Sent<SetTimedLyricsCommand>()).Lyrics!.Pages[0].Lines[0].Syllables[0].StartSeconds);
    }

    /// <summary>Short timing belongs to its own song: another song's never moves these words.</summary>
    [Fact]
    public async Task LoadAsync_AnotherSongsTimeline_IsNotUsed()
    {
        var (provider, shortPlayback, _) = ShortSong();
        using var _ = provider;
        shortPlayback.Set(Guid.NewGuid(), TenToForty_SixtyOn.Timeline());

        await provider.LoadAsync(ALoad);

        Assert.Null(Assert.Single(Sent<LoadMediaCommand>()).ShortPieces);
    }

    /// <summary>A cut switched mid-song: the page retimes and the words move with it.</summary>
    [Fact]
    public async Task ShortPlaybackChanged_MidSong_RetimesThePageAndResendsTheWords()
    {
        var (provider, shortPlayback, song) = ShortSong();
        using var _ = provider;
        RaiseConnected(Connection("Screen 1", "conn-a"));
        shortPlayback.Set(song.Media.Id, TenToForty_SixtyOn.Timeline());
        await provider.LoadAsync(ALoad);
        _screenServer.ClearReceivedCalls();

        shortPlayback.Set(song.Media.Id, (TenToForty_SixtyOn with { Cuts = [new ShortCut(40, 60, 0.9, 0, On: false)] }).Timeline());

        Assert.True(await WaitForSentAsync<SetTimedLyricsCommand>(c => c.Replacing));
        Assert.Equal([new ShortPiece(10, 100)], Assert.Single(Sent<SetShortPiecesCommand>()).Pieces);
        Assert.Equal(54, Sent<SetTimedLyricsCommand>().Last().Lyrics!.Pages[0].Lines[0].Syllables[0].StartSeconds, 6);
    }

    /// <summary>Set at load, before this song's words went anywhere: the load itself carries them.</summary>
    [Fact]
    public async Task ShortPlaybackChanged_BeforeTheLoad_SendsNothing()
    {
        var (provider, shortPlayback, song) = ShortSong();
        using var _ = provider;

        shortPlayback.Set(song.Media.Id, TenToForty_SixtyOn.Timeline());
        await Task.Delay(Settle);

        Assert.Empty(Sent<SetShortPiecesCommand>());
    }

    /// <summary>After the load and before play: given mid-song, every syllable already sung lights at once.</summary>
    [Fact]
    public async Task LoadAsync_ASong_SendsItsWordsRightAfterTheLoad()
    {
        var song = Song();
        var words = WordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        var sent = _screenServer.ReceivedCalls().Select(call => call.GetArguments()[0]).ToList();
        var load = sent.FindIndex(c => c is LoadMediaCommand);
        var lyrics = sent.FindIndex(c => c is SetTimedLyricsCommand command && ReferenceEquals(command.Lyrics, words));
        Assert.True(load >= 0 && lyrics > load, "The words did not follow the load.");
    }

    /// <summary>The screen draws the count-ins and lead-ins itself, so they reach it exactly as the
    /// provider gave them.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithCountInsAndLeadIns_SendsBothToTheScreen()
    {
        var song = Song();
        var countIn = new LyricCountIn { StartSeconds = 165.38, EndSeconds = 186.4, Position = new LyricBox(60, 282.5, 520, 35), Steps = 4, StepSeconds = 1 };
        var leadIn = new LyricLeadIn(185.2, 110.5);
        _timedLyrics.GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>()).Returns(new TimedLyrics
        {
            DurationSeconds = 300,
            Bounds = new LyricBox(0, 0, 640, 377.5),
            CountIns = [countIn],
            Pages = [new LyricPage { ShowFromSeconds = 185.2, ShowUntilSeconds = 189.4, Lines = [new LyricLine { LeadIn = leadIn }] }],
        });
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        var lyrics = Assert.Single(Sent<SetTimedLyricsCommand>()).Lyrics;
        Assert.NotNull(lyrics);
        Assert.Equal(countIn, Assert.Single(lyrics.CountIns));
        Assert.Equal(leadIn, lyrics.Pages[0].Lines[0].LeadIn);
    }

    /// <summary>Skipping the send leaves the last song's words lit over this one.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithNoWords_StillClearsTheLastSongs()
    {
        _playback.CurrentProgram.Returns(Song());
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Null(Assert.Single(Sent<SetTimedLyricsCommand>()).Lyrics);
    }

    /// <summary>A plugin that cannot read its own file costs the words, never the song.</summary>
    [Fact]
    public async Task LoadAsync_TheTimingCannotBeRead_LoadsAndClearsTheWords()
    {
        _playback.CurrentProgram.Returns(Song());
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<TimedLyrics?>>(_ => throw new InvalidDataException("bad timing"));
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Single(Sent<LoadMediaCommand>());
        Assert.Null(Assert.Single(Sent<SetTimedLyricsCommand>()).Lyrics);
    }

    /// <summary>An ad is nobody's song and has no words, as it never had.</summary>
    [Fact]
    public async Task LoadAsync_AVideoAd_SendsNoWords()
    {
        _playback.CurrentProgram.Returns(new PlaybackProgram.Playing(new Media { Title = "Ad", FilePath = "/ad.mp4" }, null));
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Empty(Sent<SetTimedLyricsCommand>());
        await _timedLyrics.DidNotReceive().GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A rebuild at a new key reloads the same song onto a screen still holding its words.</summary>
    [Fact]
    public async Task LoadAsync_TheSameSongOnTheSameScreen_SendsTheWordsOnce()
    {
        var song = Song();
        WordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));

        await provider.LoadAsync(ALoad);
        await provider.LoadAsync(ALoad);

        Assert.Single(Sent<SetTimedLyricsCommand>());
    }

    /// <summary>A screen that came back holds nothing, even under the same connection id.</summary>
    [Fact]
    public async Task LoadAsync_TheSameSongOntoAScreenThatRejoined_ResendsWithoutRereading()
    {
        var song = Song();
        var words = WordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        await provider.LoadAsync(ALoad);

        RaiseConnected(Connection("Screen 1", "conn-a"));
        await provider.LoadAsync(ALoad);

        Assert.Equal(2, Sent<SetTimedLyricsCommand>().Count(command => ReferenceEquals(command.Lyrics, words)));
        await _timedLyrics.Received(1).GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAsync_ANewSong_SendsItsOwnWords()
    {
        var first = Song();
        var second = Song() with { Media = new Media { Title = "Rosanna", FilePath = "/rosanna.mp4" } };
        WordsFor(first);
        var secondWords = WordsFor(second);
        using var provider = DrawingProvider();

        _playback.CurrentProgram.Returns(first);
        await provider.LoadAsync(ALoad);
        _playback.CurrentProgram.Returns(second);
        await provider.LoadAsync(ALoad);

        Assert.Same(secondWords, Sent<SetTimedLyricsCommand>().Last().Lyrics);
    }

    // --- the lyric progress ---

    /// <summary>One singer, sung from 10 s to 20 s, in a 90 s timing.</summary>
    private TimedLyrics SungWordsFor(PlaybackProgram.Playing song)
    {
        var words = new TimedLyrics
        {
            DurationSeconds = 90,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages =
            [
                new LyricPage
                {
                    ShowFromSeconds = 9,
                    ShowUntilSeconds = 21,
                    Lines = [new LyricLine { Syllables = [new(10, 15, "la"), new(15, 20, "la")] }],
                },
            ],
        };
        _timedLyrics.GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>()).Returns(words);
        return words;
    }

    /// <summary>Sent with the words, so a song's bars can never sit over another song's words.</summary>
    [Fact]
    public async Task LoadAsync_AVenueShowingBars_SendsTheBarsWithTheWords()
    {
        _settings.LyricProgress = LyricProgress.Bars;
        var song = Song();
        SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        var progress = Assert.Single(Sent<SetTimedLyricsCommand>()).Progress;
        Assert.NotNull(progress);
        Assert.Equal((LyricProgress.Bars, 20d, 90d), (progress.Mode, progress.LastWordSeconds, progress.DurationSeconds));
        Assert.Equal([new ScreenSungSpan(10, 20)], Assert.Single(progress.Lanes).Spans);
    }

    [Fact]
    public async Task LoadAsync_AVenueWithLyricProgressOff_SendsTheWordsAlone()
    {
        var song = Song();
        SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Null(Assert.Single(Sent<SetTimedLyricsCommand>()).Progress);
    }

    /// <summary>A venue edit reaches the song already up, without restarting anything on it.</summary>
    [Fact]
    public async Task SelectedVenueChanged_LyricProgressTurnedOnMidSong_ReplacesTheWordsWithIt()
    {
        var song = Song();
        SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        await provider.LoadAsync(ALoad);

        _settings.LyricProgress = LyricProgress.Outro;
        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<SetTimedLyricsCommand>(command =>
            command.Replacing && command.Progress?.Mode == LyricProgress.Outro));
    }

    /// <summary>An ad restarts the song clock: left on the screen, the last song's words and bars
    /// would draw over it.</summary>
    [Fact]
    public async Task LoadAsync_AVideoAdAfterASong_ClearsTheSongsWords()
    {
        _settings.LyricProgress = LyricProgress.Bars;
        var song = Song();
        SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();
        await provider.LoadAsync(ALoad);

        _playback.CurrentProgram.Returns(new PlaybackProgram.Playing(new Media { Title = "Ad", FilePath = "/ad.mp4" }, null));
        await provider.LoadAsync(ALoad);

        var cleared = Sent<SetTimedLyricsCommand>().Last();
        Assert.Equal(2, Sent<SetTimedLyricsCommand>().Count);
        Assert.Null(cleared.Lyrics);
        Assert.Null(cleared.Progress);
    }

    /// <summary>Once cleared there is nothing more to take down.</summary>
    [Fact]
    public async Task LoadAsync_TwoAdsAfterASong_ClearsTheWordsOnce()
    {
        var song = Song();
        SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();
        await provider.LoadAsync(ALoad);

        _playback.CurrentProgram.Returns(new PlaybackProgram.Playing(new Media { Title = "Ad", FilePath = "/ad.mp4" }, null));
        await provider.LoadAsync(ALoad);
        await provider.LoadAsync(ALoad);

        Assert.Equal(2, Sent<SetTimedLyricsCommand>().Count);
    }

    /// <summary>The song after the ad is read and sent afresh, not taken for one the screen holds.</summary>
    [Fact]
    public async Task LoadAsync_TheSameSongAfterAnAd_SendsItsWordsAgain()
    {
        var song = Song();
        var words = SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();
        RaiseConnected(Connection("Screen 1", "conn-a"));
        await provider.LoadAsync(ALoad);

        _playback.CurrentProgram.Returns(new PlaybackProgram.Playing(new Media { Title = "Ad", FilePath = "/ad.mp4" }, null));
        await provider.LoadAsync(ALoad);
        _playback.CurrentProgram.Returns(song);
        await provider.LoadAsync(ALoad);

        Assert.Same(words, Sent<SetTimedLyricsCommand>().Last().Lyrics);
    }

    // --- the lead-in grace ---

    private void WordsStartingAt(PlaybackProgram.Playing song, double firstWords)
        => _timedLyrics.GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>()).Returns(new TimedLyrics
        {
            DurationSeconds = 90,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages =
            [
                new LyricPage
                {
                    ShowFromSeconds = 0,
                    ShowUntilSeconds = 6,
                    Lines = [new LyricLine { Syllables = [new LyricSyllable(firstWords, firstWords + 0.5, "Hi")] }],
                },
            ],
        });

    /// <summary>The selected venue's grace (a host's own laid on), read on every song, so a venue edit
    /// takes effect from the next one.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithTimedWords_SendsTheLeadInFromTheVenuesGrace()
    {
        var first = Song();
        var second = Song() with { Media = new Media { Title = "Rosanna", FilePath = "/rosanna.mp4" } };
        WordsStartingAt(first, 1.2);
        WordsStartingAt(second, 1.2);
        using var provider = DrawingProvider();
        _settings.LeadInGraceSeconds = 5;

        _playback.CurrentProgram.Returns(first);
        await provider.LoadAsync(ALoad);
        _settings.LeadInGraceSeconds = 10;
        _playback.CurrentProgram.Returns(second);
        await provider.LoadAsync(ALoad);

        Assert.Equal([3.8, 8.8], Sent<SetTimedLyricsCommand>().Select(command => Math.Round(command.LeadInSeconds, 9)));
    }

    /// <summary>A venue that cannot be read costs the song its grace, never its words; no venue holds none.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsync_NoVenueToReadTheGraceFrom_SendsTheWordsWithNoLeadIn(bool unreadable)
    {
        var song = Song();
        WordsStartingAt(song, 0);
        _playback.CurrentProgram.Returns(song);
        if (unreadable)
            _venues.ReadSelectedVenueAsync().Returns<Task<Venue?>>(_ => throw new InvalidOperationException("database is locked"));
        else
            _venues.ReadSelectedVenueAsync().Returns((Venue?)null);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        var sent = Assert.Single(Sent<SetTimedLyricsCommand>());
        Assert.NotNull(sent.Lyrics);
        Assert.Equal(0, sent.LeadInSeconds);
    }

    /// <summary>Only words the screen draws itself are led in to: a picture with its own words is not held.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithNoTimedWords_SendsNoLeadIn()
    {
        _playback.CurrentProgram.Returns(Song());
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        _settings.LeadInGraceSeconds = 10;
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Equal(0, Assert.Single(Sent<SetTimedLyricsCommand>()).LeadInSeconds);
    }

    [Fact]
    public async Task LoadAsync_TheGraceOff_SendsNoLeadIn()
    {
        var song = Song();
        WordsStartingAt(song, 0);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Equal(0, Assert.Single(Sent<SetTimedLyricsCommand>()).LeadInSeconds);
    }

    // --- the intro card ---

    private void PagedWordsFor(PlaybackProgram.Playing song)
        => _timedLyrics.GetTimedLyricsAsync(song.Media.FilePath, Arg.Any<CancellationToken>()).Returns(new TimedLyrics
        {
            DurationSeconds = 90,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages = [new LyricPage { ShowFromSeconds = 12, ShowUntilSeconds = 16 }],
        });

    /// <summary>Words the screen draws itself get the card naming the song and who is singing it.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithWords_SendsTheIntroCardWithTheSongAndSinger()
    {
        var song = new PlaybackProgram.Playing(
            new Media { Title = "Africa", Artist = "Toto", FilePath = "/africa.mp4" }, new Performance());
        PagedWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        _playback.CurrentSingerName.Returns("DJ P");
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        var intro = Assert.Single(Sent<SetTimedLyricsCommand>()).Intro;
        Assert.NotNull(intro);
        Assert.Equal(("Africa", "Toto", "DJ P"), (intro.Title, intro.Artist, intro.Singer));
    }

    /// <summary>A picture that carries its own words carries its own intro, and sends no timing.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithNoWords_SendsNoIntroCard()
    {
        _playback.CurrentProgram.Returns(Song());
        _playback.CurrentSingerName.Returns("DJ P");
        _timedLyrics.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((TimedLyrics?)null);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Null(Assert.Single(Sent<SetTimedLyricsCommand>()).Intro);
    }

    /// <summary>With no first page there is nothing for the card to give way to.</summary>
    [Fact]
    public async Task LoadAsync_WordsWithNoPages_SendsNoIntroCard()
    {
        var song = Song();
        WordsFor(song);
        _playback.CurrentProgram.Returns(song);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        Assert.Null(Assert.Single(Sent<SetTimedLyricsCommand>()).Intro);
    }

    /// <summary>Blank reads as absent, so the screen draws no empty line where an artist would go.</summary>
    [Fact]
    public async Task LoadAsync_ASongWithNoArtistOrSinger_SendsTheIntroCardWithTitleAlone()
    {
        var song = Song();
        PagedWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        _playback.CurrentSingerName.Returns((string?)null);
        using var provider = DrawingProvider();

        await provider.LoadAsync(ALoad);

        var intro = Assert.Single(Sent<SetTimedLyricsCommand>()).Intro;
        Assert.NotNull(intro);
        Assert.Equal(("Africa", (string?)null, (string?)null), (intro.Title, intro.Artist, intro.Singer));
    }

    /// <summary>A venue whose card is an image in the library.</summary>
    private Guid Branding(ImageScaling? venueScaling = null, string format = "PNG")
    {
        var id = Guid.NewGuid();

        _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { BrandingImageMediaId = id, BrandingImageScaling = venueScaling },
        });
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "Card", FilePath = "/card.png", Format = format, ImageScaling = ImageScaling.Original });

        return id;
    }

    // --- the layout and what it places ---

    [Fact]
    public async Task SelectedVenueChanged_SendsTheVenuesLayout()
    {
        _settings.ScreenLayout = new ScreenLayout
        {
            Items =
            [
                new() { Item = ScreenItem.SongTitle, Slot = ScreenSlot.Top, Order = 1, Size = ScreenItemSize.Large, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Order = 0, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Bottom, Moments = ScreenMoments.All },
            ],
            TopGap = 1,
            BottomGap = 0,
        };
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>());
        var layout = Sent<SetScreenLayoutCommand>().Last();
        Assert.Equal(ScreenLayouts.Items, layout.Items.Select(i => i.Item));
        var song = layout.Items.Single(i => i.Item == ScreenItem.SongTitle);
        Assert.Equal((ScreenSlot.Top, 1, ScreenItemSize.Large, ScreenMoments.Singing), (song.Slot, song.Order, song.Size, song.Moments));
        Assert.Equal(0, layout.Items.Single(i => i.Item == ScreenItem.SingerName).Order);
        Assert.Equal(ScreenSlot.Off, layout.Items.Single(i => i.Item == ScreenItem.GuestQrCode).Slot);
        Assert.Equal((1, 0), (layout.TopGap, layout.BottomGap));
    }

    /// <summary>A layout being edited shows on the screen as it changes, and clearing it puts the
    /// saved layout back.</summary>
    [Fact]
    public async Task ScreenLayoutDraft_ForTheSelectedVenue_IsWhatTheScreenShowsUntilCleared()
    {
        var venue = new Venue { Id = Guid.NewGuid(), Name = "The Bar", Settings = _settings };
        _venues.ReadSelectedVenueAsync().Returns(venue);
        var drafts = new ScreenLayoutDraftService(_realBroker);
        using var provider = DrawingProvider(ServicesWith(drafts));

        await drafts.ShowAsync(venue.Id, new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Top, Moments = ScreenMoments.All }],
        });

        // Sent as a draft, so the screen shows everything placed even with nothing to say yet.
        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>(layout =>
            layout.Draft && layout.Items.Single(i => i.Item == ScreenItem.Marquee).Slot == ScreenSlot.Top));
        Assert.True(await WaitForMarqueeAsync(marquee => marquee.Message == "Tonight"));
        _screenServer.ClearReceivedCalls();

        await drafts.ClearAsync();

        // The venue's own: marquee on (the fixture's), along the bottom; no longer a draft.
        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>(layout =>
            !layout.Draft && layout.Items.Single(i => i.Item == ScreenItem.Marquee).Slot == ScreenSlot.Bottom));
    }

    /// <summary>Only the bars follow the layout, so dragging in the editor mid-song must not read the
    /// song's timing again on every step.</summary>
    [Fact]
    public async Task ScreenLayoutDraft_MidSong_ResendsTheWordsWithoutReadingThemAgain()
    {
        var venue = new Venue { Id = Guid.NewGuid(), Name = "The Bar", Settings = _settings };
        _venues.ReadSelectedVenueAsync().Returns(venue);
        var song = Song();
        SungWordsFor(song);
        _playback.CurrentProgram.Returns(song);
        var drafts = new ScreenLayoutDraftService(_realBroker);
        using var provider = DrawingProvider(ServicesWith(drafts));
        RaiseConnected(Connection("Screen 1", "conn-a"));
        await provider.LoadAsync(ALoad);
        _timedLyrics.ClearReceivedCalls();

        await drafts.ShowAsync(venue.Id, new ScreenLayout());

        Assert.True(await WaitForSentAsync<SetTimedLyricsCommand>(command => command.Replacing && command.Lyrics is not null));
        await _timedLyrics.DidNotReceive().GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A draft leaving a component off sends it nothing to show, even with plenty to say.</summary>
    [Fact]
    public async Task ScreenLayoutDraft_LeavingAComponentOff_SendsItNothing()
    {
        var venue = new Venue { Id = Guid.NewGuid(), Name = "The Bar", Settings = _settings };
        _venues.ReadSelectedVenueAsync().Returns(venue);
        var drafts = new ScreenLayoutDraftService(_realBroker);
        using var provider = DrawingProvider(ServicesWith(drafts));

        await drafts.ShowAsync(venue.Id, new ScreenLayout());

        Assert.True(await WaitForComponentAsync(ScreenItem.Marquee));
        Assert.All(Components(ScreenItem.Marquee), sent => Assert.Null(sent.Content));
    }

    /// <summary>A draft for a venue that is not the one selected never reaches the screen.</summary>
    [Fact]
    public async Task ScreenLayoutDraft_ForAnotherVenue_LeavesTheSavedLayout()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Id = Guid.NewGuid(), Name = "The Bar", Settings = _settings });
        var drafts = new ScreenLayoutDraftService(_realBroker);
        using var provider = DrawingProvider(ServicesWith(drafts));

        await drafts.ShowAsync(Guid.NewGuid(), new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Top, Moments = ScreenMoments.All }],
        });

        Assert.True(await WaitForSentAsync<SetScreenLayoutCommand>());
        Assert.All(Sent<SetScreenLayoutCommand>(), layout =>
            Assert.Equal(ScreenSlot.Bottom, layout.Items.Single(i => i.Item == ScreenItem.Marquee).Slot));
    }

    [Fact]
    public async Task PlaybackChanged_TellsTheScreenWhoIsOn()
    {
        _settings.ScreenLayout = ScreenLayouts.Templates.Single(t => t.Id == "classic").Layout;
        using var provider = DrawingProvider();
        _playback.CurrentPerformance.Returns(new Performance());
        _playback.CurrentSingerName.Returns("Jess");
        _playback.CurrentMedia.Returns(new Media { Title = "Neon Harbour", Artist = "The Static Hours", FilePath = "/song.mp4" });

        _realBroker.Announce(new PlaybackChanged());

        Assert.True(await WaitForComponentAsync<SingerNameContent>(ScreenItem.SingerName, singer => singer.Name == "Jess"));
        Assert.True(await WaitForComponentAsync<SongTitleContent>(ScreenItem.SongTitle,
            song => song is { Title: "Neon Harbour", Artist: "The Static Hours" }));
    }

    [Fact]
    public async Task UpNextChanged_TellsTheScreenWhoIsNext()
    {
        _settings.ScreenLayout = ScreenLayouts.Templates.Single(t => t.Id == "bar-tv").Layout;
        _upNext.ReadAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<UpNextEntry>)[new UpNextEntry { Position = 1, Singer = "Marco", Title = "Paper Comets" }]);
        using var provider = DrawingProvider();

        _realBroker.Announce(new UpNextChanged());

        Assert.True(await WaitForComponentAsync<UpNextContent>(ScreenItem.UpNext, next => next is { Singer: "Marco", Song: "Paper Comets" }));
    }

    [Fact]
    public async Task ALogoPlaced_IsSentTheVenuesPicture()
    {
        Branding();
        var settings = (await _venues.ReadSelectedVenueAsync())!.Settings;
        var logo = Picture();
        settings.VenueLogoMediaId = logo;
        settings.ScreenLayout = new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.VenueLogo, Slot = ScreenSlot.Top, Moments = ScreenMoments.All }],
        };
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForComponentAsync<VenueLogoContent>(ScreenItem.VenueLogo, sent => sent.ImageUrl.Contains(logo.ToString())));
    }

    /// <summary>The placeholder image stays the idle card and no longer doubles as the logo.</summary>
    [Fact]
    public async Task ALogoPlaced_AtAVenueWithOnlyAPlaceholderImage_IsSentNothing_WhileTheCardStillShows()
    {
        var card = Branding();
        var settings = (await _venues.ReadSelectedVenueAsync())!.Settings;
        settings.ScreenLayout = new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.VenueLogo, Slot = ScreenSlot.Top, Moments = ScreenMoments.All }],
        };
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForSentAsync<ShowImageCommand>(image => image.Url.Contains(card.ToString())));
        Assert.True(await WaitForComponentAsync(ScreenItem.VenueLogo));
        Assert.All(Components(ScreenItem.VenueLogo), command => Assert.Null(command.Content));
    }

    [Fact]
    public async Task AHostLogoPlaced_IsSentTheHostsPicture()
    {
        Branding();
        var settings = (await _venues.ReadSelectedVenueAsync())!.Settings;
        var logo = Picture();
        settings.HostLogoMediaId = logo;
        settings.ScreenLayout = new ScreenLayout
        {
            Items = [new() { Item = ScreenItem.HostLogo, Slot = ScreenSlot.Bottom, Moments = ScreenMoments.All }],
        };
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForComponentAsync<HostLogoContent>(ScreenItem.HostLogo, sent => sent.ImageUrl.Contains(logo.ToString())));
    }

    /// <summary>Off in every layout a venue has today: a host logo chosen shows nowhere until placed.</summary>
    [Fact]
    public async Task AHostLogoChosen_ButNotPlaced_IsSentNothing()
    {
        Branding();
        var settings = (await _venues.ReadSelectedVenueAsync())!.Settings;
        settings.HostLogoMediaId = Picture();
        using var provider = DrawingProvider();

        _realBroker.Announce(new SelectedVenueChanged());

        Assert.True(await WaitForComponentAsync(ScreenItem.HostLogo));
        Assert.All(Components(ScreenItem.HostLogo), command => Assert.Null(command.Content));
    }

    /// <summary>A picture in the library, for a logo.</summary>
    private Guid Picture()
    {
        var id = Guid.NewGuid();
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "Logo", FilePath = "/logo.png", Format = "PNG" });
        return id;
    }

    private IServiceProvider ServicesWith(IScreenLayoutDraftService drafts) => new ServiceCollection()
        .AddSingleton(_upNext).AddSingleton(_qrCodes).AddSingleton(_breakMusic).AddSingleton(_playback)
        .AddSingleton(_library).AddSingleton(_streams).AddSingleton(_timedLyrics)
        .AddSingleton(drafts)
        .BuildServiceProvider();

    /// <summary>A layout command read back as a layout, so the layout rules can answer about it.</summary>
    private static ScreenLayout LayoutOf(SetScreenLayoutCommand command) => new()
    {
        Items = [.. command.Items.Select(i => new ScreenLayoutItem { Item = i.Item, Slot = i.Slot, Order = i.Order, Size = i.Size, Moments = i.Moments })],
        TopGap = command.TopGap,
        BottomGap = command.BottomGap,
    };

    /// <summary>What the screen was sent for one component, in order.</summary>
    private List<SetScreenComponentCommand> Components(ScreenItem item)
        => [.. Sent<SetScreenComponentCommand>().Where(command => command.Item == item)];

    /// <summary>Every marquee the screen was sent that had something to show.</summary>
    private List<MarqueeContent> Marquees()
        => [.. Components(ScreenItem.Marquee).Select(command => command.Content).OfType<MarqueeContent>()];

    private Task<bool> WaitForComponentAsync(ScreenItem item)
        => WaitForSentAsync<SetScreenComponentCommand>(command => command.Item == item);

    private Task<bool> WaitForComponentAsync<TContent>(ScreenItem item, Func<TContent, bool>? matches = null)
        where TContent : ScreenComponentContent
        => WaitForSentAsync<SetScreenComponentCommand>(command =>
            command.Item == item && command.Content is TContent content && (matches?.Invoke(content) ?? true));

    private Task<bool> WaitForMarqueeAsync(Func<MarqueeContent, bool>? matches = null)
        => WaitForComponentAsync(ScreenItem.Marquee, matches);

    private List<TCommand> Sent<TCommand>() where TCommand : IScreenCommand
        => [.. _screenServer.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
            .Select(call => call.GetArguments()[0])
            .OfType<TCommand>()];

    // A connect reaches the redraw from a pool thread, so the clock is stepped until the send shows.
    private Task<bool> WaitForSentAsync<TCommand>(Func<TCommand, bool>? matches = null)
        where TCommand : IScreenCommand
        => _time.AdvanceUntilAsync(Settle, () => Sent<TCommand>().Any(command => matches?.Invoke(command) ?? true));

    private static IScreenProvider AvailableLauncher()
    {
        var launcher = Substitute.For<IScreenProvider>();
        launcher.IsAvailable.Returns(true);

        return launcher;
    }
}
