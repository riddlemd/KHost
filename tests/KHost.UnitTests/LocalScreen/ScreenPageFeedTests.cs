using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>Another page's copy of the room's page messages: the same message for the same command,
/// through the one mapping the screen app drives its own window with.</summary>
public class ScreenPageFeedTests
{
    private readonly List<string> _copy = [];
    private readonly List<string> _room = [];
    private readonly ScreenPageFeed _feed;
    private readonly StreamMediaPlayer _roomPlayer = new(NullLogger<StreamMediaPlayer>.Instance);

    public ScreenPageFeedTests()
    {
        _feed = new ScreenPageFeed(_copy.Add);
        _roomPlayer.SendToBrowser = _room.Add;
    }

    public static TheoryData<string> Commands => new()
    {
        nameof(LoadMediaCommand), nameof(PlayCommand), nameof(PauseCommand), nameof(StopCommand), nameof(SeekCommand),
        nameof(SetTimedLyricsCommand), nameof(SetScreenThemeCommand), nameof(SetVisualizerCommand), nameof(ShowImageCommand),
    };

    private static IScreenCommand Command(string name) => name switch
    {
        nameof(LoadMediaCommand) => new LoadMediaCommand
        {
            StreamUrl = "http://localhost:5251/media/s1/stream.m3u8",
            StreamStartOffset = TimeSpan.FromSeconds(12),
            Tempo = 25,
            Graphics = new ScreenGraphics(ScreenGraphics.CdgKind, "http://localhost:5251/media/s1/karaoke.cdg"),
        },
        nameof(PlayCommand) => new PlayCommand(),
        nameof(PauseCommand) => new PauseCommand(),
        nameof(StopCommand) => new StopCommand { FadeDuration = TimeSpan.FromSeconds(3) },
        nameof(SeekCommand) => new SeekCommand { Position = TimeSpan.FromSeconds(42) },
        nameof(SetTimedLyricsCommand) => new SetTimedLyricsCommand { Lyrics = null, LeadInSeconds = 2 },
        nameof(SetScreenThemeCommand) => new SetScreenThemeCommand { Background = "#101010", LyricsSung = "#ff00ff" },
        nameof(SetVisualizerCommand) => new SetVisualizerCommand { Enabled = false },
        nameof(ShowImageCommand) => new ShowImageCommand { Url = "http://localhost:5251/media/card.png" },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    // Held against the room's own player driven the way ScreenIpcController drives it, after the same load.
    [Theory]
    [MemberData(nameof(Commands))]
    public void Send_AnyCommand_IsTheMessageTheRoomsPageGets(string name)
    {
        var load = (LoadMediaCommand)Command(nameof(LoadMediaCommand));
        _feed.Send(load);
        _roomPlayer.LoadStream(load.StreamUrl, load.StreamStartOffset, load.Tempo, load.Stems, load.IsGraphicsOnly, load.ShortPieces, load.Reload, load.SongVolume, load.Graphics);

        Assert.True(_feed.Send(Command(name)));
        Drive(_roomPlayer, Command(name));

        Assert.Equal(_room[^1], _copy[^1]);
    }

    // The copy keeps its own song: a seek is turned into the stream's seconds by the last load.
    [Fact]
    public void Send_ASeek_IsInTheLoadedStreamsSeconds()
    {
        _feed.Send(new LoadMediaCommand { StreamUrl = "http://h/s.m3u8", StreamStartOffset = TimeSpan.FromSeconds(10), Tempo = -50 });
        _feed.Send(new SeekCommand { Position = TimeSpan.FromSeconds(40) });

        using var seek = JsonDocument.Parse(_copy[^1]);
        Assert.Equal("seek", seek.RootElement.GetProperty("type").GetString());
        Assert.Equal(60.0, seek.RootElement.GetProperty("position").GetDouble(), 3);
    }

    // Closing the window and the computer's sound are the screen app's own business; no page hears them.
    [Fact]
    public void Send_ACommandThePageHasNoMessageFor_SaysSo()
    {
        Assert.False(_feed.Send(new CloseWindowCommand()));
        Assert.False(_feed.Send(new SetSystemAudioCommand { Allowed = true }));
        Assert.Empty(_copy);
    }

    private static void Drive(StreamMediaPlayer player, IScreenCommand command)
    {
        switch (command)
        {
            case LoadMediaCommand c: player.LoadStream(c.StreamUrl, c.StreamStartOffset, c.Tempo, c.Stems, c.IsGraphicsOnly, c.ShortPieces, c.Reload, c.SongVolume, c.Graphics); break;
            case PlayCommand: player.Play(); break;
            case PauseCommand: player.Pause(); break;
            case StopCommand c: player.Stop(c.FadeDuration); break;
            case SeekCommand c: player.Seek(c.Position); break;
            case SetTimedLyricsCommand c: player.SetTimedLyrics(c); break;
            case SetScreenThemeCommand c: player.SetScreenTheme(c); break;
            case SetVisualizerCommand c: player.SetVisualizer(c); break;
            case ShowImageCommand c: player.ShowImage(c.Url, c.Scaling, c.IsAd, c.Blank); break;
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
    }
}
