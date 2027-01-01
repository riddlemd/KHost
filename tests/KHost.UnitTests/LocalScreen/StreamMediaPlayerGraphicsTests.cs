using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>Graphics the page draws itself (a CD+G over the venue's background) ride the load to the page.</summary>
public sealed class StreamMediaPlayerGraphicsTests : IAsyncDisposable
{
    private const string Graphics = "http://127.0.0.1:5251/media/s1/karaoke.cdg";

    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];
    private readonly ScreenIpcController _controller;

    public StreamMediaPlayerGraphicsTests()
    {
        _player.SendToBrowser = message => { lock (_sentToPage) _sentToPage.Add(message); };
        _client.SendStateAsync(Arg.Any<IScreenState>()).Returns(true);
        _controller = new ScreenIpcController(_client, _player, NullLogger<ScreenIpcController>.Instance);
    }

    public async ValueTask DisposeAsync() => await _controller.DisposeAsync();

    private JsonElement? LastLoad()
    {
        lock (_sentToPage)
        {
            return _sentToPage
                .Select(message => JsonDocument.Parse(message).RootElement)
                .LastOrDefault(message => message.TryGetProperty("type", out var type) && type.GetString() == "load") is { ValueKind: JsonValueKind.Object } load
                ? load
                : null;
        }
    }

    [Fact]
    public void LoadStream_WithGraphics_HandsThePageTheirKindAndAddress()
    {
        _player.LoadStream("http://127.0.0.1:5251/media/s1/stream.m3u8", TimeSpan.Zero, graphics: new ScreenGraphics(ScreenGraphics.CdgKind, Graphics));

        var graphics = LastLoad()!.Value.GetProperty("graphics");
        Assert.Equal("cdg", graphics.GetProperty("kind").GetString());
        Assert.Equal(Graphics, graphics.GetProperty("url").GetString());
    }

    [Fact]
    public void LoadStream_WithoutGraphics_SaysNone()
        => Assert.Equal(JsonValueKind.Null, LoadStreamAndRead().GetProperty("graphics").ValueKind);

    private JsonElement LoadStreamAndRead()
    {
        _player.LoadStream("http://127.0.0.1:5251/media/s1/stream.m3u8", TimeSpan.Zero);
        return LastLoad()!.Value;
    }

    /// <summary>The host's command is what reaches the player: the graphics must not fall off on the way.</summary>
    [Fact]
    public async Task ALoadFromTheHost_CarriesItsGraphicsToThePage()
    {
        _client.CommandReceived += Raise.EventWith(new ScreenCommandReceivedEventArgs
        {
            Command = new LoadMediaCommand
            {
                StreamUrl = "http://127.0.0.1:5251/media/s1/stream.m3u8",
                Graphics = new ScreenGraphics(ScreenGraphics.CdgKind, Graphics),
            },
        });

        for (var waited = 0; LastLoad() is null && waited < 5000; waited += 20) await Task.Delay(20);

        Assert.Equal(Graphics, LastLoad()!.Value.GetProperty("graphics").GetProperty("url").GetString());
    }
}
