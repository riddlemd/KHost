using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using KHost.LocalScreen.SystemAudio;
using KHost.UnitTests.LocalScreen.SystemAudio;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The host's App Setting reaches the screen's capture, and a song's play stops it.</summary>
public class ScreenIpcControllerSystemAudioTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly FakeSystemAudioCapture _capture = new();
    private readonly SystemAudioFeed _feed;
    private readonly ScreenIpcController _controller;

    public ScreenIpcControllerSystemAudioTests()
    {
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(true);
        _feed = new SystemAudioFeed(_capture, NullLogger.Instance, work => work());
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance, _feed);
    }

    public async ValueTask DisposeAsync()
    {
        await _controller.DisposeAsync();
        _feed.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Receive(IScreenCommand command)
        => _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = command });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetSystemAudio_IsWhatTheFeedAllows(bool allowed)
    {
        Receive(new SetSystemAudioCommand { Allowed = allowed });

        Assert.Equal(allowed, _feed.Available);
    }

    [Fact]
    public void Play_StopsListeningToTheComputer()
    {
        Receive(new SetSystemAudioCommand { Allowed = true });
        _feed.Listen(true);

        Receive(new PlayCommand());

        Assert.False(_capture.Running);
    }

    [Fact]
    public void Load_LeavesTheComputerListenedTo_UntilTheSongPlays()
    {
        Receive(new SetSystemAudioCommand { Allowed = true });
        _feed.Listen(true);

        Receive(new LoadMediaCommand { StreamUrl = "http://host/stream/a.m3u8" });

        Assert.True(_capture.Running);
    }
}
