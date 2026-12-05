using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>A short version's pieces reach the page with the load, and again when the host switches
/// a cut mid-song (Beta: short mode).</summary>
public class StreamMediaPlayerShortTests
{
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];

    public StreamMediaPlayerShortTests() => _player.SendToBrowser = _sentToPage.Add;

    [Fact]
    public void LoadStream_WithPieces_HandsThemToThePage()
    {
        _player.LoadStream(null, TimeSpan.Zero, stems: [], pieces: [new ShortPiece(10, 40), new ShortPiece(60, 100)]);

        Assert.Equal("[{\"from\":10,\"to\":40},{\"from\":60,\"to\":100}]", Last("load").GetProperty("pieces").GetRawText());
    }

    [Fact]
    public void LoadStream_WithoutPieces_SendsNone()
    {
        _player.LoadStream(null, TimeSpan.Zero);

        Assert.Equal(JsonValueKind.Null, Last("load").GetProperty("pieces").ValueKind);
    }

    [Fact]
    public void SetShortPieces_TellsThePageToRetime()
    {
        _player.SetShortPieces([new ShortPiece(0, 100)]);

        Assert.Equal("[{\"from\":0,\"to\":100}]", Last("short-pieces").GetProperty("pieces").GetRawText());
    }

    private JsonElement Last(string type)
        => _sentToPage.Select(m => JsonDocument.Parse(m).RootElement).Last(e => e.GetProperty("type").GetString() == type);
}
