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
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(true);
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

    /// <summary>A blank hide leaves the screen empty, with no placeholder text.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HideImage_TellsThePageWhetherItIsBlank(bool blank)
    {
        _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs { Command = new HideImageCommand { Blank = blank } });

        using var page = JsonDocument.Parse(Assert.Single(_sentToPage, m => m.Contains("hide-image")));
        Assert.Equal(blank, page.RootElement.GetProperty("blank").GetBoolean());
    }

    /// <summary>A page joining mid-ad is left blank at the ad's end only when told.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShowImage_TellsThePageWhetherABlankIsUnderTheAd(bool blank)
    {
        _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs
        {
            Command = new ShowImageCommand { Url = "http://host/media/image/ad", IsAd = true, Blank = blank },
        });

        using var page = JsonDocument.Parse(Assert.Single(_sentToPage, m => m.Contains("show-image")));
        Assert.Equal(blank, page.RootElement.GetProperty("blank").GetBoolean());
    }

    /// <summary>The page puts the venue's picture back after a song, never an ad's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShowImage_TellsThePageWhetherItIsAnAd(bool ad)
    {
        _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs
        {
            Command = new ShowImageCommand { Url = "http://host/media/image/a", IsAd = ad },
        });

        using var page = JsonDocument.Parse(Assert.Single(_sentToPage, m => m.Contains("show-image")));
        Assert.Equal(ad, page.RootElement.GetProperty("ad").GetBoolean());
    }
}
