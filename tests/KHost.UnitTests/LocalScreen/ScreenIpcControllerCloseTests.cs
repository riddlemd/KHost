using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The host closes a screen it launched by asking it to close its window, so it exits as its
/// close button would and macOS removes the copy of the app it made at launch (#23).</summary>
public class ScreenIpcControllerCloseTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly ScreenIpcController _controller;

    public ScreenIpcControllerCloseTests()
    {
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(true);
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _controller.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private void Receive(IScreenCommand command)
        => _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = command });

    [Fact]
    public async Task CloseWindowCommand_AsksForTheWindowToClose()
    {
        var asked = new TaskCompletionSource();
        _controller.CloseRequested += (_, _) => asked.TrySetResult();

        Receive(new CloseWindowCommand());

        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AnotherCommand_LeavesTheWindowOpen()
    {
        var asked = false;
        _controller.CloseRequested += (_, _) => asked = true;
        var played = new TaskCompletionSource();
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(_ => { played.TrySetResult(); return true; });

        Receive(new PlayCommand());
        await played.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(asked);
    }
}
