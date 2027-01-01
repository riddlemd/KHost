using System.Text.Json;
using System.Threading.Channels;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;

namespace KHost.UserInterface.Services.HostDisplay;

/// <summary>The host display's copy of the room: every command KHost sends the Local Display that the
/// words or the song's picture are drawn from, as the page messages the screen app hands its own window,
/// plus the room screen's playback reports as <c>playhead</c> messages. Read by the host display page
/// over <c>/host-display/feed</c> (<see cref="KHost.UserInterface.Endpoints.HostDisplayEndpoints"/>).</summary>
/// <remarks>
/// <para>It listens and never sends: it holds no way to reach a screen or the playback service, is never
/// registered as a screen, and passes on no end of a song. It only hears <see cref="IScreenServer"/>'s
/// <see cref="IScreenServer.CommandSent"/> and <see cref="IScreenServer.StateReceived"/>, so it shows
/// only what a Local Display is being sent; with no Local Display up (a Cast receiver, or nothing)
/// there is nothing to copy, and the page says so.</para>
/// <para>A page that joins mid-song (the console's dashboard opened again) is handed what it needs to
/// draw the room as it is: the theme, the loaded song, its words, the last playhead and whether the
/// host has it playing.</para>
/// </remarks>
public sealed class HostDisplayFeed : IHostedService, IDisposable
{
    /// <summary>Messages one page may fall behind by before the oldest are dropped.</summary>
    internal const int SubscriberCapacity = 1024;

    private static readonly JsonSerializerOptions PageJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IScreenServer _server;
    private readonly ILogger<HostDisplayFeed> _logger;
    private readonly ScreenPageFeed _pages;
    private readonly Lock _lock = new();
    private readonly List<Channel<string>> _subscribers = [];

    // What the last command turned into; filled by _pages' callback, under _lock.
    private readonly List<string> _captured = [];

    // What a page joining now is handed, in this order. Guarded by _lock.
    private bool _screenConnected;
    private string? _theme;
    private string? _load;
    private string? _loadedStream;
    private string? _words;
    private string? _playhead;
    private string? _transport;
    private bool _started;

    public HostDisplayFeed(IScreenServer server, ILogger<HostDisplayFeed> logger)
    {
        _server = server;
        _logger = logger;
        _pages = new ScreenPageFeed(_captured.Add);
    }

    /// <summary>The commands a page following the room's playhead draws from; everything else the room
    /// is sent (its visualizer, layout, stills, beds, levels) is none of the host display's.</summary>
    internal static bool IsRelayed(IScreenCommand command) => command
        is LoadMediaCommand
        or PlayCommand
        or PauseCommand
        or StopCommand
        or SeekCommand
        or SetTimedLyricsCommand
        or SetScreenThemeCommand;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_started) return;
            _started = true;
        }

        _server.CommandSent += OnCommandSent;
        _server.StateReceived += OnStateReceived;
        _server.ScreenConnected += OnScreenConnected;
        _server.ScreenDisconnected += OnScreenDisconnected;

        var any = false;
        await foreach (var _ in _server.GetConnectedScreensAsync().WithCancellation(cancellationToken))
        {
            any = true;
            break;
        }

        if (any) SetScreenConnected(true);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _server.CommandSent -= OnCommandSent;
        _server.StateReceived -= OnStateReceived;
        _server.ScreenConnected -= OnScreenConnected;
        _server.ScreenDisconnected -= OnScreenDisconnected;

        lock (_lock)
        {
            foreach (var subscriber in _subscribers) subscriber.Writer.TryComplete();
            _subscribers.Clear();
        }
    }

    /// <summary>A page's place on the feed: first what it needs to draw the room as it is now, then
    /// every message from here on. Dispose it when the page goes.</summary>
    public HostDisplaySubscription Subscribe()
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(SubscriberCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

        lock (_lock)
        {
            foreach (var message in Snapshot()) channel.Writer.TryWrite(message);
            _subscribers.Add(channel);
        }

        return new HostDisplaySubscription(channel.Reader, () => Unsubscribe(channel));
    }

    /// <summary>How many pages are on the feed now.</summary>
    internal int SubscriberCount
    {
        get { lock (_lock) return _subscribers.Count; }
    }

    private void Unsubscribe(Channel<string> channel)
    {
        lock (_lock) _subscribers.Remove(channel);
        channel.Writer.TryComplete();
    }

    /// <summary>Call under <see cref="_lock"/>.</summary>
    private IEnumerable<string> Snapshot()
    {
        yield return StateMessage(_screenConnected);
        if (_theme is not null) yield return _theme;
        if (_load is not null) yield return _load;
        if (_words is not null) yield return _words;
        // Ahead of the play: the page then knows where the song is before a play could start its lead-in.
        if (_load is not null && _playhead is not null) yield return _playhead;
        if (_load is not null && _transport is not null) yield return _transport;
    }

    private void OnCommandSent(object? sender, ScreenCommandSentEventArgs e) => Relay(e.Command);

    /// <summary>Turns one command the room's screen was sent into its page message, keeps what a page
    /// joining later needs, and hands it to every page on the feed.</summary>
    internal void Relay(IScreenCommand command)
    {
        if (!IsRelayed(command)) return;

        lock (_lock)
        {
            _captured.Clear();
            if (!_pages.Send(command) || _captured.Count == 0) return;
            var message = _captured[^1];

            switch (command)
            {
                // A load starts the program over: what was played, sought or reported was the old stream's.
                case LoadMediaCommand load:
                    _load = message;
                    _loadedStream = StreamKey(load.StreamUrl);
                    _playhead = null;
                    _transport = null;
                    break;
                case PlayCommand or PauseCommand:
                    _transport = message;
                    break;
                // The program is over once stopped; a play during the fade comes with a load of its own.
                case StopCommand:
                    _load = null;
                    _loadedStream = null;
                    _playhead = null;
                    _transport = null;
                    break;
                case SetTimedLyricsCommand:
                    _words = message;
                    break;
                case SetScreenThemeCommand:
                    _theme = message;
                    break;
            }

            Broadcast(message);
        }
    }

    private void OnStateReceived(object? sender, ScreenStateReceivedEventArgs e)
    {
        if (e.State is ScreenPlaybackState state) Follow(state);
    }

    /// <summary>A report from the room's screen, handed on as where its song is. Only for the stream now
    /// loaded (an older stream's report would move the clock to another song's place), never a song's
    /// end: the host display ends nothing, the host's stop does.</summary>
    internal void Follow(ScreenPlaybackState state)
    {
        if (state.HasEnded || state.SampledAtUtc is not { } sampledAt) return;

        var message = JsonSerializer.Serialize(new
        {
            type = "playhead",
            position = state.Position.TotalSeconds,
            playing = state.IsPlaying,
            holding = state.IsHolding,
            sampledAtEpochMs = (DateTime.SpecifyKind(sampledAt, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalMilliseconds,
        }, PageJson);

        lock (_lock)
        {
            if (_load is null || StreamKey(state.StreamUrl) != _loadedStream) return;

            _playhead = message;
            Broadcast(message);
        }
    }

    private void OnScreenConnected(object? sender, ScreenConnectionEventArgs e) => SetScreenConnected(true);

    /// <summary>The Local Display went: whatever it was showing is gone from the room, so it goes from
    /// the host's square too, whether or not the host got to stop it first.</summary>
    private void OnScreenDisconnected(object? sender, ScreenConnectionEventArgs e)
    {
        bool loaded, worded;
        lock (_lock)
        {
            loaded = _load is not null;
            worded = _words is not null;
        }

        if (loaded) Relay(new StopCommand());
        if (worded) Relay(new SetTimedLyricsCommand { Lyrics = null });

        SetScreenConnected(false);
    }

    private void SetScreenConnected(bool connected)
    {
        lock (_lock)
        {
            if (_screenConnected == connected) return;
            _screenConnected = connected;
            Broadcast(StateMessage(connected));
        }

        _logger.LogInformation("Host display: {State}", connected ? "following the Local Display" : "no Local Display to follow");
    }

    private static string StateMessage(bool screenConnected)
        => JsonSerializer.Serialize(new { type = "host-display", screenConnected }, PageJson);

    /// <summary>Call under <see cref="_lock"/>.</summary>
    private void Broadcast(string message)
    {
        foreach (var subscriber in _subscribers) subscriber.Writer.TryWrite(message);
    }

    /// <summary>A stream address as both the load and the screen's report name it: the screen is sent
    /// the address rewritten for the host address it reached (<c>ScreenServerService.ReachableFrom</c>),
    /// so only the path and query are compared.</summary>
    internal static string StreamKey(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.PathAndQuery
            : url ?? string.Empty;
}

/// <summary>One page's place on <see cref="HostDisplayFeed"/>.</summary>
public sealed class HostDisplaySubscription : IDisposable
{
    private readonly Action _leave;
    private int _disposed;

    internal HostDisplaySubscription(ChannelReader<string> messages, Action leave)
    {
        Messages = messages;
        _leave = leave;
    }

    /// <summary>The page messages, in order.</summary>
    public ChannelReader<string> Messages { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _leave();
    }
}
