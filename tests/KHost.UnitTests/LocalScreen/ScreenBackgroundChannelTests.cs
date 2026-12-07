using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The bed must stay off the song's channel both ways: report nothing, retire nothing.</summary>
public class ScreenBackgroundChannelTests : IAsyncDisposable
{
    private readonly IScreenClient _client = Substitute.For<IScreenClient>();
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];
    private readonly List<IScreenState> _sentToHost = [];
    private readonly ScreenIpcController _controller;

    public ScreenBackgroundChannelTests()
    {
        _player.SendToBrowser = _sentToPage.Add;
        _client.SendStateAsync(Arg.Do<IScreenState>(_sentToHost.Add)).Returns(Task.CompletedTask);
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
    public void LoadBackground_SendsTheBedToThePage()
    {
        _player.LoadBackground("http://host/media/bed/stream.m3u8", autoPlay: true);

        Assert.Contains(_sentToPage, m => m.Contains("bg-load") && m.Contains("stream.m3u8"));
    }

    [Fact]
    public void LoadBackground_DoesNotTouchTheSongChannel()
    {
        _player.LoadBackground("http://host/media/bed/stream.m3u8", autoPlay: true);

        Assert.DoesNotContain(_sentToPage, m => m.Contains("\"load\""));
        Assert.Null(_player.Info);
    }

    [Fact]
    public void BackgroundVolume_IsSentSeparatelyFromTheSongVolume()
    {
        _player.SetBackgroundVolume(0.25f);

        Assert.Contains(_sentToPage, m => m.Contains("bg-volume"));
        Assert.DoesNotContain(_sentToPage, m => m.Contains("\"volume\""));
    }

    [Fact]
    public void StopBackground_ClearsTheBedWithoutStoppingTheSong()
    {
        _player.LoadBackground("http://host/media/bed/stream.m3u8", autoPlay: true);
        _player.StopBackground(TimeSpan.FromSeconds(2));

        Assert.Equal(2000, PageMessage("bg-stop").GetProperty("fadeMs").GetDouble());
        Assert.DoesNotContain(_sentToPage, m => m.Contains("\"stop\""));
    }

    // Routing this through "ended" would run the singer's performance to completion because a bed
    // track finished, which is the whole reason the page reports it separately.
    [Fact]
    public void BackgroundEndedFromThePage_RaisesBackgroundEndedNotPlaybackEnded()
    {
        var background = 0;
        var playback = 0;
        _player.BackgroundEnded += (_, _) => background++;
        _player.PlaybackEnded += (_, _) => playback++;

        Assert.True(_player.HandleBrowserMessage("""{"type":"bg-ended"}"""));

        Assert.Equal(1, background);
        Assert.Equal(0, playback);
    }

    [Fact]
    public void SongEndedFromThePage_DoesNotRaiseBackgroundEnded()
    {
        var background = 0;
        _player.BackgroundEnded += (_, _) => background++;

        Assert.True(_player.HandleBrowserMessage("""{"type":"ended"}"""));

        Assert.Equal(0, background);
    }

    [Fact]
    public void BackgroundEnded_ReportsBackgroundStateToTheHost()
    {
        _player.HandleBrowserMessage("""{"type":"bg-ended"}""");

        var state = Assert.IsType<ScreenBackgroundState>(Assert.Single(_sentToHost));
        Assert.True(state.HasEnded);
    }

    // The host acts only on a bed that has ended; a reply to every break-music command was a signed
    // round trip it threw away, holding the next command behind it. Nor may it be playback state:
    // that would tell the host the song had moved.
    [Fact]
    public void ABackgroundCommand_SendsTheHostNothing()
    {
        Receive(new PlayBackgroundCommand());

        Assert.Empty(_sentToHost);
    }

    [Fact]
    public void ASongCommand_StillRepliesWithPlaybackState()
    {
        Receive(new PauseCommand());

        Assert.IsType<ScreenPlaybackState>(Assert.Single(_sentToHost));
    }

    [Fact]
    public void LoadBackgroundCommand_ReachesThePlayer()
    {
        Receive(new LoadBackgroundCommand { StreamUrl = "http://host/media/bed/stream.m3u8" });

        Assert.Equal("http://host/media/bed/stream.m3u8", PageMessage("bg-load").GetProperty("url").GetString());
    }

    [Fact]
    public void LoadBackgroundCommand_WithAFadeIn_HandsThePageItsLength()
    {
        Receive(new LoadBackgroundCommand { StreamUrl = "http://host/media/bed/stream.m3u8", FadeIn = TimeSpan.FromSeconds(1.5) });

        Assert.Equal(1500, PageMessage("bg-load").GetProperty("fadeInMs").GetInt32());
    }

    [Fact]
    public void LoadBackgroundCommand_WithNoFadeIn_HandsThePageNone()
    {
        Receive(new LoadBackgroundCommand { StreamUrl = "http://host/media/bed/stream.m3u8" });

        Assert.Equal(0, PageMessage("bg-load").GetProperty("fadeInMs").GetInt32());
    }

    [Fact]
    public void MuteBackgroundCommand_HandsThePageTheSilenceAndItsFade()
    {
        Receive(new MuteBackgroundCommand { Muted = true, Fade = TimeSpan.FromSeconds(1.5) });

        var message = PageMessage("bg-mute");
        Assert.True(message.GetProperty("muted").GetBoolean());
        Assert.Equal(1500, message.GetProperty("fadeMs").GetInt32());
    }

    [Fact]
    public void MuteBackgroundCommand_Unmuted_HandsThePageNoSilence()
    {
        Receive(new MuteBackgroundCommand { Muted = false, Fade = TimeSpan.Zero });

        var message = PageMessage("bg-mute");
        Assert.False(message.GetProperty("muted").GetBoolean());
        Assert.Equal(0, message.GetProperty("fadeMs").GetInt32());
    }

    [Fact]
    public void SetBackgroundVolumeCommand_ReachesThePlayer()
    {
        Receive(new SetBackgroundVolumeCommand { Volume = 0.3f });

        Assert.Equal(0.3f, PageMessage("bg-volume").GetProperty("value").GetSingle());
    }

    // Nothing on this screen can pick the next bed track or stop this one while the host is away,
    // so it is paused alongside the song rather than left playing to an empty desk.
    [Fact]
    public void LosingTheHost_PausesTheBedAsWellAsTheSong()
    {
        _player.LoadBackground("http://host/media/bed/stream.m3u8", autoPlay: true);
        _sentToPage.Clear();

        _player.SetHostLost(true);

        Assert.Contains(_sentToPage, m => m.Contains("bg-pause"));
        Assert.Contains(_sentToPage, m => m.Contains("\"pause\""));
    }

    /// <summary>The one message of a type the page was sent.</summary>
    private JsonElement PageMessage(string type)
        => JsonDocument.Parse(Assert.Single(_sentToPage, m => JsonDocument.Parse(m).RootElement.GetProperty("type").GetString() == type)).RootElement;
}
