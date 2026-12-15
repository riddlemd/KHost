using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The page says a song or a bed ended once. An end the link could not carry (skipped while
/// re-registering, or lost with the connection) is kept and sent again once the screen is registered
/// again, or the host never advances: the show stalls on a song that has already finished.</summary>
public class ScreenIpcControllerPendingEndTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<IScreenState> _sentToHost = [];
    private readonly ScreenIpcController _controller;

    /// <summary>What the client answers each send with; true is the host having taken it.</summary>
    private Func<IScreenState, Task<bool>> _answer = _ => Task.FromResult(true);

    public ScreenIpcControllerPendingEndTests()
    {
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(call =>
        {
            lock (_sentToHost) _sentToHost.Add(call.Arg<IScreenState>());
            return _answer(call.Arg<IScreenState>());
        });
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _controller.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private const string Song = "http://host/media/a/stream.m3u8";

    private void SongEnds() => _player.HandleBrowserMessage("""{"type":"ended","position":150,"sampledAtEpochMs":1790000000000}""");

    private void BedEnds() => _player.HandleBrowserMessage("""{"type":"bg-ended"}""");

    private void Receive(IScreenCommand command)
        => _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = command });

    private void LinkGoes(ScreenClientState state) => _client.StateChanged += Raise.EventWith(
        new ScreenClientStateChangedEventArgs { OldState = ScreenClientState.Reconnecting, NewState = state });

    private List<ScreenPlaybackState> EndsSent()
    {
        lock (_sentToHost) return [.. _sentToHost.OfType<ScreenPlaybackState>().Where(s => s.HasEnded)];
    }

    private List<ScreenBackgroundState> BedEndsSent()
    {
        lock (_sentToHost) return [.. _sentToHost.OfType<ScreenBackgroundState>().Where(s => s.HasEnded)];
    }

    /// <summary>The sends are detached from the event that starts them, so give them a moment.</summary>
    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(5);
    }

    /// <summary>Lets any detached send that should not happen have its chance to.</summary>
    private static Task SettleAsync() => Task.Delay(50);

    [Fact]
    public async Task AnEndSkippedWhileReregistering_IsSentAgainOnceTheScreenIsRegistered()
    {
        _player.LoadStream(Song, TimeSpan.Zero);
        _answer = _ => Task.FromResult(false);
        SongEnds();
        await UntilAsync(() => EndsSent().Count == 1);

        _answer = _ => Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await UntilAsync(() => EndsSent().Count == 2);

        var ends = EndsSent();
        Assert.Equal(2, ends.Count);
        // The same end, stamped when it happened: the host drops one sampled before a later load or
        // seek, so a resend can never retire a song the host has since moved on to.
        Assert.Equal(ends[0].SampledAtUtc, ends[1].SampledAtUtc);
        Assert.Equal(Song, ends[1].StreamUrl);
    }

    /// <summary>A send lost with its connection used to throw out of a fire-and-forget task that only
    /// expected <see cref="InvalidOperationException"/>, and the end went with it.</summary>
    [Fact]
    public async Task AnEndLostWithTheConnection_IsSentAgainOnceTheScreenIsRegistered()
    {
        _answer = _ => Task.FromException<bool>(new IOException("The connection went away mid-send."));
        SongEnds();
        await UntilAsync(() => EndsSent().Count == 1);

        _answer = _ => Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await UntilAsync(() => EndsSent().Count == 2);

        Assert.Equal(2, EndsSent().Count);
    }

    [Fact]
    public async Task AnEndTheHostTook_IsNotSentAgain()
    {
        SongEnds();
        await UntilAsync(() => EndsSent().Count == 1);

        LinkGoes(ScreenClientState.Connected);
        await SettleAsync();

        Assert.Single(EndsSent());
    }

    /// <summary>Kept until the host takes it, not for one more try.</summary>
    [Fact]
    public async Task AnEndStillNotTaken_IsSentAgainAtTheNextRegistrationToo()
    {
        _answer = _ => Task.FromResult(false);
        SongEnds();
        await UntilAsync(() => EndsSent().Count == 1);
        LinkGoes(ScreenClientState.Connected);
        await UntilAsync(() => EndsSent().Count == 2);

        _answer = _ => Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await UntilAsync(() => EndsSent().Count == 3);
        LinkGoes(ScreenClientState.Connected);
        await SettleAsync();

        Assert.Equal(3, EndsSent().Count);
    }

    /// <summary>The host loading a song (a new one, or the same one replayed onto the rejoined
    /// screen) has moved past the old end, and that load plays out to an end of its own.</summary>
    [Fact]
    public async Task ASongLoadedSince_DropsTheOldSongsEnd()
    {
        _answer = _ => Task.FromResult(false);
        SongEnds();
        await UntilAsync(() => EndsSent().Count == 1);

        Receive(new LoadMediaCommand { StreamUrl = "http://host/media/b/stream.m3u8" });
        _answer = _ => Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await SettleAsync();

        Assert.Single(EndsSent());
    }

    [Fact]
    public async Task ABedEndSkippedWhileReregistering_IsSentAgainOnceTheScreenIsRegistered()
    {
        _answer = _ => Task.FromResult(false);
        BedEnds();
        await UntilAsync(() => BedEndsSent().Count == 1);

        _answer = _ => Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await UntilAsync(() => BedEndsSent().Count == 2);

        Assert.Equal(2, BedEndsSent().Count);
    }

    /// <summary>Unlike a song's end, a second bed end is not harmless: the host would take another
    /// track out of the pool. So one the host took is never sent again.</summary>
    [Fact]
    public async Task ABedEndTheHostTook_IsNotSentAgain()
    {
        BedEnds();
        await UntilAsync(() => BedEndsSent().Count == 1);

        LinkGoes(ScreenClientState.Connected);
        await SettleAsync();

        Assert.Single(BedEndsSent());
    }

    [Theory]
    [MemberData(nameof(BedMovedOn))]
    public async Task ABedLoadedOrStoppedSince_DropsTheOldBedsEnd(IScreenCommand command)
    {
        _answer = _ => Task.FromResult(false);
        BedEnds();
        await UntilAsync(() => BedEndsSent().Count == 1);

        Receive(command);
        _answer = _ => Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await SettleAsync();

        Assert.Single(BedEndsSent());
    }

    public static TheoryData<IScreenCommand> BedMovedOn => new()
    {
        new LoadBackgroundCommand { StreamUrl = "http://host/media/bed2/stream.m3u8" },
        new StopBackgroundCommand(),
    };

    /// <summary>One end failing to send must not keep the other from the host.</summary>
    [Fact]
    public async Task ASongEndLostWithTheConnection_DoesNotHoldBackTheBedEnd()
    {
        _answer = _ => Task.FromResult(false);
        SongEnds();
        BedEnds();
        await UntilAsync(() => BedEndsSent().Count == 1);

        _answer = state => state is ScreenPlaybackState
            ? Task.FromException<bool>(new IOException("The connection went away mid-send."))
            : Task.FromResult(true);
        LinkGoes(ScreenClientState.Connected);
        await UntilAsync(() => BedEndsSent().Count == 2);

        Assert.Equal(2, BedEndsSent().Count);
    }

    /// <summary>A registration landing while the end is still on its way waits for that send rather
    /// than sending a second copy beside it.</summary>
    [Fact]
    public async Task ARegistrationDuringTheSend_SendsNoSecondBedEnd()
    {
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = _ => held.Task;
        BedEnds();
        await UntilAsync(() => BedEndsSent().Count == 1);

        LinkGoes(ScreenClientState.Connected);
        await SettleAsync();
        _answer = _ => Task.FromResult(true);
        held.SetResult(true);
        await SettleAsync();

        Assert.Single(BedEndsSent());
    }

    /// <summary>An end arriving while an older one is still on its way is a new one to deliver.</summary>
    [Fact]
    public async Task ANewerSongEndArrivingDuringTheSend_IsStillSent()
    {
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = _ => held.Task;
        SongEnds();
        await UntilAsync(() => EndsSent().Count == 1);

        _player.HandleBrowserMessage("""{"type":"ended","position":150,"sampledAtEpochMs":1790000009000}""");
        _answer = _ => Task.FromResult(true);
        held.SetResult(true);
        await UntilAsync(() => EndsSent().Count == 2);

        Assert.Equal(2, EndsSent().Count);
    }

    [Fact]
    public async Task ANewerBedEndArrivingDuringTheSend_IsStillSent()
    {
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = _ => held.Task;
        BedEnds();
        await UntilAsync(() => BedEndsSent().Count == 1);

        BedEnds();
        _answer = _ => Task.FromResult(true);
        held.SetResult(true);
        await UntilAsync(() => BedEndsSent().Count == 2);

        Assert.Equal(2, BedEndsSent().Count);
    }

    /// <summary>The 1s ticker runs detached too: a failed report must not escape it.</summary>
    [Fact]
    public async Task APeriodicReportThatFails_DoesNotThrow()
    {
        _answer = _ => Task.FromException<bool>(new IOException("The connection went away mid-send."));

        var report = await Record.ExceptionAsync(() => _controller.SendCurrentStateAsync());

        Assert.Null(report);
    }
}
