using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The page keeps the venue's picture through a song only when told the hide is for one, so
/// the flag has to survive the trip from the host's command to the page message.</summary>
public class ScreenIpcControllerImageTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];
    private readonly ScreenIpcController _controller;

    public ScreenIpcControllerImageTests()
    {
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(Task.CompletedTask);
        _player.SendToBrowser = _sentToPage.Add;
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _controller.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HideImage_TellsThePageWhetherItIsForASong(bool forSong)
    {
        _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = new HideImageCommand { ForSong = forSong } });

        using var page = JsonDocument.Parse(Assert.Single(_sentToPage, m => m.Contains("hide-image")));
        Assert.Equal(forSong, page.RootElement.GetProperty("forSong").GetBoolean());
    }
}
