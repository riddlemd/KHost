using System.Security.Cryptography;
using KHost.IPC.SignalR.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.IPC.SignalR;

internal sealed class ScreenServerService : IScreenServer, IHubCallback
{
    public sealed class ServiceOptions
    {
        public const string SectionName = "ScreenServer";

        /// <summary>Caps live hub connections before a screen registers, to bound a LAN flood.</summary>
        /// <remarks>A connection from this machine is admitted past it, and any connection that has
        /// not registered within <see cref="RegistrationDeadline"/> is dropped.</remarks>
        public int MaxConcurrentConnections { get; set; } = 20;
    }

    /// <summary>Caps registered screens apart from the connection cap; reusing an id isn't new.</summary>
    /// <remarks>The host drives one display at a time, and a hand-launched second screen would
    /// otherwise simply join and be sent a song it was never chosen for.</remarks>
    private const int MaxRegisteredScreens = 1;

    /// <summary>How long a connection may hold a slot without registering.</summary>
    /// <remarks>The screen registers moments after it connects. The host listens on every address, so
    /// without a deadline anything on the venue network could open connections that never register
    /// and keep them, filling the cap for the night.</remarks>
    internal static readonly TimeSpan RegistrationDeadline = TimeSpan.FromSeconds(10);

    private readonly IHubContext<ScreenHub> _hubContext;
    private readonly IScreenKeyStore _keyStore;
    private readonly ServiceOptions _options;
    private readonly ILogger<ScreenServerService>? _logger;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, ScreenConnection> _connections = [];
    private readonly HashSet<string> _liveConnectionIds = [];
    private readonly Dictionary<string, SessionAuth> _sessions = [];
    private readonly Dictionary<string, ITimer> _registrationDeadlines = [];

    /// <summary>Guards every dictionary above. None of the sections it wraps await, so a plain
    /// non-reentrant lock is enough; the per-session <see cref="SessionAuth.SendGate"/> is the one
    /// that still needs a <see cref="SemaphoreSlim"/>, because it wraps the actual send.</summary>
    private readonly Lock _lock = new();

    public event EventHandler<ScreenConnectionEventArgs>? ScreenConnected;
    public event EventHandler<ScreenConnectionEventArgs>? ScreenDisconnected;
    public event EventHandler<ScreenStateReceivedEventArgs>? StateReceived;
    public event EventHandler<ScreenCommandSentEventArgs>? CommandSent;

    public ScreenServerService(
        IHubContext<ScreenHub> hubContext,
        IScreenKeyStore keyStore,
        IOptions<ServiceOptions>? options = null,
        ILogger<ScreenServerService>? logger = null,
        TimeProvider? time = null)
    {
        _hubContext = hubContext;
        _keyStore = keyStore;
        _options = options?.Value ?? new ServiceOptions();
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    bool IHubCallback.TryAcquireConnectionSlot(string connectionId, bool isLoopback, Action abort)
    {
        lock (_lock)
        {
            // The screen runs on this machine, so a cap filled from the network never keeps it out.
            if (!isLoopback && _liveConnectionIds.Count >= _options.MaxConcurrentConnections) return false;
            if (!_liveConnectionIds.Add(connectionId)) return false;

            _registrationDeadlines[connectionId] = _time.CreateTimer(
                _ => DropIfUnregistered(connectionId, abort), null, RegistrationDeadline, Timeout.InfiniteTimeSpan);

            return true;
        }
    }

    void IHubCallback.ReleaseConnectionSlot(string connectionId)
    {
        lock (_lock) { _liveConnectionIds.Remove(connectionId); }
    }

    /// <summary>Runs once per connection, at its deadline, whether or not it is still here.</summary>
    private void DropIfUnregistered(string connectionId, Action abort)
    {
        lock (_lock)
        {
            if (_registrationDeadlines.Remove(connectionId, out var deadline)) deadline.Dispose();

            // Gone already: its slot was released, and an abort now would reach nothing of use.
            if (!_liveConnectionIds.Contains(connectionId)) return;
            if (_sessions.TryGetValue(connectionId, out var session) && session.Key is not null) return;
        }

        _logger?.LogWarning(
            "Dropped connection {ConnectionId}: it did not register within {Seconds}s",
            connectionId, RegistrationDeadline.TotalSeconds);

        // Outside the lock: the abort runs the hub's disconnect, which releases the slot under it.
        abort();
    }

    string IHubCallback.BeginSession(string connectionId)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

        lock (_lock) { _sessions[connectionId] = new SessionAuth { Nonce = nonce }; }

        return nonce;
    }

    string? IHubCallback.TryRegisterScreen(string connectionId, string? hostAddress, string envelopeJson)
    {
        var envelope = SignedEnvelope.TryParse(envelopeJson);
        if (envelope is null) return "its registration could not be read";

        var key = _keyStore.GetKey(envelope.ScreenId);
        if (key is null)
        {
            const string reason = "no key is provisioned for it";
            _logger?.LogWarning("Refused registration for '{ScreenId}': {Reason}", envelope.ScreenId, reason);
            return reason;
        }

        ScreenConnection conn;

        lock (_lock)
        {
            // Every refusal below says why, and is sent to the screen as well as logged: a
            // screen told nothing reads an abort as a lost connection rather than a refusal.
            if (!_sessions.TryGetValue(connectionId, out var session))
            {
                const string reason = "no session was begun for this connection";
                _logger?.LogWarning(
                    "Refused registration for '{ScreenId}': {Reason} ({ConnectionId})",
                    envelope.ScreenId, reason, connectionId);

                return reason;
            }

            if (!ScreenMessageAuth.Verify(key, session.Nonce, envelope.Seq, envelope.Payload, envelope.Mac))
            {
                const string reason = "the signature did not verify";
                _logger?.LogWarning("Refused registration for '{ScreenId}': {Reason}", envelope.ScreenId, reason);

                return reason;
            }

            if (envelope.Seq <= session.ExpectedInboundSeq)
            {
                var reason = $"sequence {envelope.Seq} is not past {session.ExpectedInboundSeq}";
                _logger?.LogWarning("Refused registration for '{ScreenId}': {Reason}", envelope.ScreenId, reason);

                return reason;
            }

            var payload = RegisterPayload.TryParse(envelope.Payload);
            if (payload is null)
            {
                const string reason = "its payload could not be read";
                _logger?.LogWarning("Refused registration for '{ScreenId}': {Reason}", envelope.ScreenId, reason);

                return reason;
            }

            // A re-registration under an existing id overwrites in place; it doesn't count against the cap.
            if (!_connections.ContainsKey(envelope.ScreenId) && _connections.Count >= MaxRegisteredScreens)
            {
                // Logged and sent to the screen: told nothing, it reads a refused cap as a crash
                // from the operator's side of the room.
                var reason = $"{_connections.Count} of {MaxRegisteredScreens} screens are already registered";
                _logger?.LogWarning("Refused registration for '{ScreenId}': {Reason}", envelope.ScreenId, reason);

                return reason;
            }

            session.Key = key;
            session.ScreenId = envelope.ScreenId;
            session.ExpectedInboundSeq = envelope.Seq;

            conn = new ScreenConnection
            {
                ScreenId = envelope.ScreenId,
                ConnectionId = connectionId,
                HostAddress = hostAddress,
                Capabilities = payload.ToCapabilities(),
            };
            _connections[envelope.ScreenId] = conn;
        }

        // Raised outside the lock, the same as TryAcceptState raises StateReceived: a subscriber
        // that calls back in (e.g. BroadcastCommandAsync) would otherwise re-enter this non-reentrant lock.
        ScreenConnected?.Invoke(this, new ScreenConnectionEventArgs { Connection = conn });
        return null;
    }

    bool IHubCallback.TryAcceptState(string connectionId, string envelopeJson)
    {
        var envelope = SignedEnvelope.TryParse(envelopeJson);
        if (envelope is null) return false;

        IScreenState? state;

        lock (_lock)
        {
            // Every refusal says why: the hub drops the link on any of them, and the screen then
            // shows "Lost the host".
            if (!_sessions.TryGetValue(connectionId, out var session) || session.Key is null)
            {
                _logger?.LogWarning(
                    "Refused state from '{ScreenId}': {ConnectionId} has not registered", envelope.ScreenId, connectionId);

                return false;
            }

            if (envelope.ScreenId != session.ScreenId)
            {
                _logger?.LogWarning(
                    "Refused state from '{ScreenId}': {ConnectionId} registered as '{Registered}'",
                    envelope.ScreenId, connectionId, session.ScreenId);

                return false;
            }

            if (!ScreenMessageAuth.Verify(session.Key, session.Nonce, envelope.Seq, envelope.Payload, envelope.Mac))
            {
                _logger?.LogWarning("Refused state from '{ScreenId}': the signature did not verify", envelope.ScreenId);

                return false;
            }

            if (envelope.Seq <= session.ExpectedInboundSeq)
            {
                _logger?.LogWarning(
                    "Refused state from '{ScreenId}': sequence {Seq} is not past {Expected}",
                    envelope.ScreenId, envelope.Seq, session.ExpectedInboundSeq);

                return false;
            }

            state = ScreenIpcSerializer.DeserializeState(envelope.Payload);
            if (state is null)
            {
                _logger?.LogWarning("Refused state from '{ScreenId}': its payload could not be read", envelope.ScreenId);

                return false;
            }

            session.ExpectedInboundSeq = envelope.Seq;
        }

        // Raised outside the lock: a handler that enumerates connected screens must not deadlock on it.
        StateReceived?.Invoke(this, new ScreenStateReceivedEventArgs { ScreenId = envelope.ScreenId, State = state });
        return true;
    }

    bool IHubCallback.IsAuthenticated(string connectionId)
    {
        lock (_lock) { return _sessions.TryGetValue(connectionId, out var session) && session.Key is not null; }
    }

    void IHubCallback.OnScreenDisconnected(string connectionId)
    {
        ScreenConnection? conn = null;

        lock (_lock)
        {
            // Null the key, not just remove the session: SendToAsync holds its own reference to this
            // object and re-checks Key under the send gate, so only nulling it there reaches that copy.
            if (_sessions.Remove(connectionId, out var session))
                session.Key = null;

            conn = _connections.Values.FirstOrDefault(c => c.ConnectionId == connectionId);
            if (conn is not null) _connections.Remove(conn.ScreenId);
        }

        if (conn is null) return;

        // Raised outside the lock, for the same reason TryRegisterScreen raises ScreenConnected there.
        ScreenDisconnected?.Invoke(this, new ScreenConnectionEventArgs { Connection = conn });
    }

    public async IAsyncEnumerable<IScreenConnection> GetConnectedScreensAsync()
    {
        List<IScreenConnection> snapshot;
        lock (_lock) { snapshot = [.. _connections.Values]; }

        foreach (var conn in snapshot)
            yield return conn;
    }

    public async Task BroadcastCommandAsync(IScreenCommand command)
    {
        // Every command is signed with the screen's own key, so it goes to that connection alone,
        // never Clients.All, which would hand it to connections that have not registered.
        List<ScreenConnection> snapshot;
        lock (_lock) { snapshot = [.. _connections.Values]; }

        await Task.WhenAll(snapshot.Select(conn => SendToAsync(conn, command)));
    }

    public async Task<bool> SendCommandAsync(string screenId, IScreenCommand command)
    {
        List<ScreenConnection> matching;
        lock (_lock) { matching = [.. _connections.Values.Where(c => c.ScreenId == screenId)]; }

        var sent = await Task.WhenAll(matching.Select(conn => SendToAsync(conn, command)));
        return sent.Any(went => went);
    }

    /// <returns>False for a screen still mid-handshake (or whose session ended), which is skipped.</returns>
    private async Task<bool> SendToAsync(ScreenConnection connection, IScreenCommand command)
    {
        var payload = ScreenIpcSerializer.SerializeCommand(Reachable(command, connection));

        // Only a screen that finished the handshake has a key; one still registering is skipped
        // rather than sent an unsigned command it would reject anyway.
        SessionAuth? session = null;
        lock (_lock)
        {
            if (_sessions.TryGetValue(connection.ConnectionId, out var found) && found.Key is not null)
                session = found;
        }

        if (session is null) return false;

        // Numbering and delivery are one step: splitting them lets two commands overtake and lose the loser.
        // Held per screen, not shared, so one slow screen doesn't block anybody else's queue.
        await session.SendGate.WaitAsync();
        try
        {
            // Re-read under the gate: a queued command may have outlived its session.
            if (session.Key is not { } key) return false;

            var seq = ++session.OutboundSeq;

            var envelope = new SignedEnvelope(
                connection.ScreenId, seq, payload, ScreenMessageAuth.Sign(key, session.Nonce, seq, payload));

            await _hubContext.Clients.Client(connection.ConnectionId).SendAsync(ScreenClientMethods.ReceiveCommand, envelope.ToJson());

            // Inside the gate, so a copy of the screen's commands keeps the order the screen gets them in.
            RaiseCommandSent(connection.ScreenId, command);
            return true;
        }
        finally { session.SendGate.Release(); }
    }

    /// <summary>Tells <see cref="CommandSent"/>'s handlers; one that throws costs the screen nothing.</summary>
    private void RaiseCommandSent(string screenId, IScreenCommand command)
    {
        var handlers = CommandSent;
        if (handlers is null) return;

        var args = new ScreenCommandSentEventArgs { ScreenId = screenId, Command = command };
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<ScreenCommandSentEventArgs>>())
        {
            try { handler(this, args); }
            catch (Exception ex) { _logger?.LogWarning(ex, "A handler of {Command} sent to {ScreenId} failed", command.GetType().Name, screenId); }
        }
    }

    private IScreenCommand Reachable(IScreenCommand command, ScreenConnection connection)
    {
        if (command is not LoadMediaCommand load) return command;

        var reachable = ReachableFrom(load, connection.HostAddress);
        if (ReferenceEquals(reachable, load)) return command;

        // Worth a line: when a screen plays nothing, the first question is which address it was
        // told to fetch from.
        _logger?.LogInformation("Screen {ScreenId} will fetch the stream from {Url}", connection.ScreenId, reachable.StreamUrl);

        return reachable;
    }

    /// <summary>The load with every address in it a screen fetches (the stream, and graphics the page
    /// draws itself) pointed at the address the screen reached the host on; the same instance when
    /// none needs it.</summary>
    internal static LoadMediaCommand ReachableFrom(LoadMediaCommand load, string? hostAddress)
    {
        var url = StreamUrlRewriter.ForScreen(load.StreamUrl, hostAddress);
        var graphicsUrl = StreamUrlRewriter.ForScreen(load.Graphics?.Url, hostAddress);

        if (ReferenceEquals(url, load.StreamUrl) && ReferenceEquals(graphicsUrl, load.Graphics?.Url)) return load;

        return WithStreamUrl(load, url, load.Graphics is { } graphics ? graphics with { Url = graphicsUrl! } : null);
    }

    /// <summary>The same load, pointed at an address the screen can actually reach.</summary>
    /// <remarks>Every property is carried, not only the one being changed. Rebuilt by hand because
    /// the command is a class and cannot be <c>with</c>-ed, which is how <c>Tempo</c> came to be
    /// silently dropped here for any screen reached on a non-loopback address: the stream was
    /// retimed and the words, which scale by it, drifted away from it. <c>ShortPieces</c>,
    /// <c>Reload</c> and <c>SongVolume</c> went missing the same way later.
    ///
    /// <para>Internal so <c>LoadMediaCommandRewriteTests</c> can hold it to that by reflection —
    /// the next property added to the command fails that test rather than going missing.</para>
    /// </remarks>
    internal static LoadMediaCommand WithStreamUrl(LoadMediaCommand load, string? streamUrl, ScreenGraphics? graphics = null) => new()
    {
        StreamUrl = streamUrl,
        StreamStartOffset = load.StreamStartOffset,
        Tempo = load.Tempo,
        Stems = load.Stems,
        IsGraphicsOnly = load.IsGraphicsOnly,
        ShortPieces = load.ShortPieces,
        Reload = load.Reload,
        SongVolume = load.SongVolume,
        Graphics = graphics ?? load.Graphics,
    };

    private sealed class SessionAuth
    {
        public required string Nonce { get; init; }
        public byte[]? Key { get; set; }
        public string? ScreenId { get; set; }
        public long ExpectedInboundSeq { get; set; }
        public long OutboundSeq { get; set; }

        /// <summary>This screen's send gate: keeps a sequence number and its send from splitting.</summary>
        /// <remarks>Per session, so a slow screen holds up only its own queue.</remarks>
        public SemaphoreSlim SendGate { get; } = new(1, 1);
    }

    private sealed class ScreenConnection : IScreenConnection
    {
        public required string ScreenId { get; init; }
        public required string ConnectionId { get; init; }
        public string? HostAddress { get; init; }
        public ScreenCapabilities Capabilities { get; init; } = ScreenCapabilities.None;
    }
}
