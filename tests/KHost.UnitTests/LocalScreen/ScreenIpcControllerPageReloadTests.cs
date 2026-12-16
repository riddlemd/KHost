using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>A screen page that loaded again (reloaded with Cmd+R on a Mac, or brought back after its
/// renderer died) holds nothing that was drawn on it: theme, layout, components and picture are gone.</summary>
public class ScreenIpcControllerPageReloadTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<IScreenState> _sentToHost = [];
    private readonly List<string> _sentToPage = [];
    private readonly ScreenIpcController _controller;

    public ScreenIpcControllerPageReloadTests()
    {
        _client.SendStateAsync(Arg.Do<IScreenState>(_sentToHost.Add)).Returns(true);
        _client.RegisterAgainAsync().Returns(true);
        _player.SendToBrowser = _sentToPage.Add;
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _controller.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private void Receive(IScreenCommand command)
        => _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = command });

    private void Transition(ScreenClientState from, ScreenClientState to)
        => _client.StateChanged += Raise.EventWith(
            _client, new ScreenClientStateChangedEventArgs { OldState = from, NewState = to });

    [Fact]
    public async Task APageThatLoadedAgain_HasTheHostDrawEverythingAgain()
    {
        await _controller.RedrawPageAsync().WaitAsync(TimeSpan.FromSeconds(5));

        await _client.Received(1).RegisterAgainAsync();
    }

    [Fact]
    public async Task APageThatLoadedAgain_NoLongerReportsTheOldPagesSongAsPlaying()
    {
        _player.HandleBrowserMessage("""{"type":"state","position":83,"playing":true,"sampledAtEpochMs":1765900000000}""");

        await _controller.RedrawPageAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Receive(new PauseCommand());

        var answer = Assert.IsType<ScreenPlaybackState>(Assert.Single(_sentToHost));
        Assert.False(answer.IsPlaying);
    }

    [Fact]
    public async Task APageThatLoadedWhileTheHostIsLost_IsToldSoAgain()
    {
        Transition(ScreenClientState.Connected, ScreenClientState.Disconnected);
        _sentToPage.Clear();

        await _controller.RedrawPageAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(_sentToPage, m => m.Contains("hostLost") && m.Contains("true"));
        // The host draws everything when the link comes back; there is nothing to register on now.
        await _client.DidNotReceive().RegisterAgainAsync();
    }

    [Fact]
    public async Task ARegistrationThatThrows_IsNotLetOutOfTheDetachedRedraw()
    {
        _client.RegisterAgainAsync().Returns<bool>(_ => throw new InvalidOperationException("link went"));

        await _controller.RedrawPageAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }
}
