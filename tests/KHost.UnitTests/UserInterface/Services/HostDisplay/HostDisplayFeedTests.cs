using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.UserInterface.Services.HostDisplay;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services.HostDisplay;

/// <summary>The host display's copy of the room: what the Local Display is sent, as its page messages,
/// and where the room's song is, handed to every square on the feed; never a word back.</summary>
public class HostDisplayFeedTests : IAsyncLifetime
{
    private const string Stream = "http://localhost:5251/media/s1/stream.m3u8";

    private readonly IScreenServer _server = Substitute.For<IScreenServer>();
    private readonly HostDisplayFeed _feed;
    private static readonly DateTime Sampled = new(2027, 1, 1, 20, 0, 0, DateTimeKind.Utc);

    public HostDisplayFeedTests()
    {
        _server.GetConnectedScreensAsync().Returns(_ => AsyncEnumerable.Empty<IScreenConnection>());
        _feed = new HostDisplayFeed(_server, NullLogger<HostDisplayFeed>.Instance);
    }

    public async ValueTask InitializeAsync() => await _feed.StartAsync(CancellationToken.None);

    public ValueTask DisposeAsync()
    {
        _feed.Dispose();
        return ValueTask.CompletedTask;
    }

    private void Sent(IScreenCommand command)
        => _server.CommandSent += Raise.EventWith(_server, new ScreenCommandSentEventArgs { ScreenId = "Screen 1", Command = command });

    private void Reported(IScreenState state)
        => _server.StateReceived += Raise.EventWith(_server, new ScreenStateReceivedEventArgs { ScreenId = "Screen 1", State = state });

    private static ScreenPlaybackState Report(double seconds, string? stream = Stream, bool playing = true, bool ended = false) => new()
    {
        StreamUrl = stream,
        IsPlaying = playing,
        Position = TimeSpan.FromSeconds(seconds),
        SampledAtUtc = Sampled,
        HasEnded = ended,
    };

    private static List<JsonElement> Read(HostDisplaySubscription subscription)
    {
        var messages = new List<JsonElement>();
        while (subscription.Messages.TryRead(out var raw)) messages.Add(JsonDocument.Parse(raw).RootElement.Clone());
        return messages;
    }

    private static string Type(JsonElement message) => message.GetProperty("type").GetString()!;

    [Fact]
    public void ACommandTheRoomIsSent_ReachesEverySquareAsItsPageMessage()
    {
        using var first = _feed.Subscribe();
        using var second = _feed.Subscribe();
        Read(first);
        Read(second);

        Sent(new LoadMediaCommand { StreamUrl = Stream, StreamStartOffset = TimeSpan.FromSeconds(12) });

        foreach (var subscription in new[] { first, second })
        {
            var load = Assert.Single(Read(subscription));
            Assert.Equal("load", Type(load));
            Assert.Equal(Stream, load.GetProperty("url").GetString());
            Assert.Equal(12, load.GetProperty("songOffsetSeconds").GetDouble());
        }
    }

    public static TheoryData<IScreenCommand> NotTheHostDisplays => new()
    {
        new SetVisualizerCommand { Enabled = true, PresetName = "x" },
        new ShowImageCommand { Url = "http://localhost:5251/media/card.png" },
        new LoadBackgroundCommand { StreamUrl = "http://localhost:5251/media/bed.m3u8", AutoPlay = true },
        new SetVolumeCommand { Volume = 0.5f },
        new SetScreenStateCommand { PerformanceUnderWay = true },
        new ShowNextSingerCommand { Singer = "Ana" },
    };

    // The rest of what the room is sent (its picture, beds, level, cards) is none of the square's.
    [Theory]
    [MemberData(nameof(NotTheHostDisplays))]
    public void WhatTheSquareDoesNotDraw_IsNotRelayed(IScreenCommand command)
    {
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Sent(command);

        Assert.Empty(Read(subscription));
    }

    [Fact]
    public void AReportOfTheLoadedStream_IsHandedOnAsWhereTheRoomsSongIs()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Reported(Report(61.5));

        var playhead = Assert.Single(Read(subscription));
        Assert.Equal("playhead", Type(playhead));
        Assert.Equal(61.5, playhead.GetProperty("position").GetDouble());
        Assert.True(playhead.GetProperty("playing").GetBoolean());
        Assert.False(playhead.GetProperty("holding").GetBoolean());
        Assert.Equal((Sampled - DateTime.UnixEpoch).TotalMilliseconds, playhead.GetProperty("sampledAtEpochMs").GetDouble());
    }

    // The screen is sent the address rewritten for how it reached the host; it is still the same stream.
    [Fact]
    public void AReportNamingTheStreamByAnotherHostAddress_StillCounts()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Reported(Report(5, stream: "http://127.0.0.1:5251/media/s1/stream.m3u8"));

        Assert.Single(Read(subscription));
    }

    [Fact]
    public void AReportOfAnotherStream_WouldMoveTheClockToAnotherSong_SoIsDropped()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Reported(Report(200, stream: "http://localhost:5251/media/old/stream.m3u8"));

        Assert.Empty(Read(subscription));
    }

    // The square ends nothing: the host's own stop takes the song off it.
    [Fact]
    public void ASongsEnd_IsNeverHandedOn()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Reported(Report(180, ended: true));
        Reported(new ScreenBackgroundState { HasEnded = true });

        Assert.Empty(Read(subscription));
    }

    [Fact]
    public void AReportWithNothingLoaded_IsDropped()
    {
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Reported(Report(3));

        Assert.Empty(Read(subscription));
    }

    // The dashboard opened again mid-song: the square draws the room as it is now.
    [Fact]
    public void ASquareJoiningMidSong_IsHandedTheRoomAsItIs_PlayheadBeforeThePlay()
    {
        Sent(new SetScreenThemeCommand { LyricsSung = "#ff00ff" });
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        Sent(new SetTimedLyricsCommand { Lyrics = null, LeadInSeconds = 2 });
        Sent(new PlayCommand());
        Sent(new SeekCommand { Position = TimeSpan.FromSeconds(50) });
        Reported(Report(60));

        using var subscription = _feed.Subscribe();

        Assert.Equal(["host-display", "screen-theme", "load", "timed-lyrics", "playhead", "play"], Read(subscription).Select(Type));
    }

    [Fact]
    public void ASquareJoiningWhilePaused_IsToldItIsPaused()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        Sent(new PlayCommand());
        Sent(new PauseCommand());

        using var subscription = _feed.Subscribe();

        Assert.Equal("pause", Type(Read(subscription)[^1]));
    }

    [Fact]
    public void ANewLoad_StartsTheProgramOver()
    {
        Sent(new LoadMediaCommand { StreamUrl = "http://localhost:5251/media/old/stream.m3u8" });
        Sent(new PlayCommand());
        Reported(Report(100, stream: "http://localhost:5251/media/old/stream.m3u8"));
        Sent(new LoadMediaCommand { StreamUrl = Stream });

        using var subscription = _feed.Subscribe();

        var messages = Read(subscription);
        Assert.Equal(["host-display", "load"], messages.Select(Type));
        Assert.Equal(Stream, messages[1].GetProperty("url").GetString());
    }

    [Fact]
    public void AStop_EndsTheProgramForASquareJoiningLater()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        Sent(new PlayCommand());
        using var watching = _feed.Subscribe();
        Read(watching);

        Sent(new StopCommand { FadeDuration = TimeSpan.FromSeconds(2) });

        Assert.Equal("stop", Type(Assert.Single(Read(watching))));
        using var later = _feed.Subscribe();
        Assert.Equal(["host-display"], Read(later).Select(Type));
    }

    [Fact]
    public void TheLocalDisplayGoing_TakesTheSongOffTheSquare()
    {
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        Sent(new SetTimedLyricsCommand { Lyrics = null });
        _server.ScreenConnected += Raise.EventWith(_server, new ScreenConnectionEventArgs { Connection = Substitute.For<IScreenConnection>() });
        using var subscription = _feed.Subscribe();
        Assert.True(Read(subscription)[0].GetProperty("screenConnected").GetBoolean());

        _server.ScreenDisconnected += Raise.EventWith(_server, new ScreenConnectionEventArgs { Connection = Substitute.For<IScreenConnection>() });

        var messages = Read(subscription);
        Assert.Equal(["stop", "timed-lyrics", "host-display"], messages.Select(Type));
        Assert.False(messages[2].GetProperty("screenConnected").GetBoolean());
    }

    [Fact]
    public async Task AScreenAlreadyUpAtStart_IsFollowedFromTheFirstSquare()
    {
        var server = Substitute.For<IScreenServer>();
        server.GetConnectedScreensAsync().Returns(_ => new[] { Substitute.For<IScreenConnection>() }.ToAsyncEnumerable());
        using var feed = new HostDisplayFeed(server, NullLogger<HostDisplayFeed>.Instance);
        await feed.StartAsync(CancellationToken.None);

        using var subscription = feed.Subscribe();

        Assert.True(Read(subscription)[0].GetProperty("screenConnected").GetBoolean());
    }

    // However the night goes, the feed only listens: it never sends the screen anything.
    [Fact]
    public async Task TheFeed_NeverSendsAScreenAnything()
    {
        using var subscription = _feed.Subscribe();
        Sent(new LoadMediaCommand { StreamUrl = Stream });
        Sent(new PlayCommand());
        Reported(Report(10));
        Reported(Report(180, ended: true));
        Sent(new StopCommand());
        _server.ScreenDisconnected += Raise.EventWith(_server, new ScreenConnectionEventArgs { Connection = Substitute.For<IScreenConnection>() });
        Read(subscription);

        await _server.DidNotReceiveWithAnyArgs().BroadcastCommandAsync(default!);
        await _server.DidNotReceiveWithAnyArgs().SendCommandAsync(default!, default!);
    }

    [Fact]
    public void ASquareThatGoes_IsLetGo()
    {
        var subscription = _feed.Subscribe();
        Read(subscription);
        Assert.Equal(1, _feed.SubscriberCount);

        subscription.Dispose();
        subscription.Dispose();

        Assert.Equal(0, _feed.SubscriberCount);
        Assert.True(subscription.Messages.Completion.IsCompleted, "the page's stream ends");
    }

    [Fact]
    public void Stopped_LetsGoOfTheServer()
    {
        _feed.Dispose();
        using var subscription = _feed.Subscribe();
        Read(subscription);

        Sent(new LoadMediaCommand { StreamUrl = Stream });

        Assert.Empty(Read(subscription));
    }
}
