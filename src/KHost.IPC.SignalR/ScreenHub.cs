using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KHost.IPC.SignalR;

internal sealed class ScreenHub : Hub
{
    private readonly IHubCallback _callback;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<ScreenHub> _logger;

    public ScreenHub(IHubCallback callback, IHostApplicationLifetime lifetime, ILogger<ScreenHub> logger)
    {
        _callback = callback;
        _lifetime = lifetime;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        // SignalR closes its links once, as stopping begins, and Kestrel cannot close a WebSocket itself: a screen
        // that reconnects in the gap would hold the exit open for the whole shutdown timeout.
        if (_lifetime.ApplicationStopping.IsCancellationRequested)
        {
            _logger.LogInformation("Dropped connection {ConnectionId}: the host is shutting down", Context.ConnectionId);
            Context.Abort();
            return;
        }

        // Rejected before the cap-holder set gains an entry: Abort() still runs OnDisconnectedAsync,
        // whose ReleaseConnectionSlot is a no-op for a connectionId that was never acquired. The
        // abort is handed over too: the server drops a connection that never registers.
        if (!_callback.TryAcquireConnectionSlot(Context.ConnectionId, IsFromThisMachine(), Context.Abort))
        {
            _logger.LogWarning("Dropped connection {ConnectionId}: the connection cap is full", Context.ConnectionId);
            Context.Abort();
            return;
        }

        // The nonce every message on this connection must be signed against. Sent before the screen
        // registers, so the screen can prove it holds the key without the key ever crossing the wire.
        var nonce = _callback.BeginSession(Context.ConnectionId);
        await Clients.Caller.SendAsync(ScreenClientMethods.Session, nonce);

        await base.OnConnectedAsync();
    }

    /// <summary>The screen runs on this machine and connects over loopback.</summary>
    /// <remarks><c>IPAddress.IsLoopback</c> also reads an IPv4-mapped address as loopback.</remarks>
    private bool IsFromThisMachine()
        => Context.GetHttpContext()?.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _callback.ReleaseConnectionSlot(Context.ConnectionId);
        _callback.OnScreenDisconnected(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task RegisterScreenAsync(string envelopeJson)
    {
        // The address this screen connected to, not one we pick: a host with several interfaces
        // must hand each screen the one it already routed to.
        var hostAddress = Context.GetHttpContext()?.Connection.LocalIpAddress?.ToString();

        // A registration that does not verify is a stranger or a forgery. Drop the connection
        // rather than leave it half-open.
        var refusalReason = _callback.TryRegisterScreen(Context.ConnectionId, hostAddress, envelopeJson);
        if (refusalReason is not null)
        {
            _logger.LogWarning(
                "Dropped connection {ConnectionId}: its registration was refused ({Reason})", Context.ConnectionId, refusalReason);

            // Sent before the abort: without it the screen sees only the connection die, which reads
            // as a network failure rather than the refusal it actually was.
            try { await Clients.Caller.SendAsync(ScreenClientMethods.RegistrationRefused, refusalReason); }
            catch (Exception ex) { _logger.LogDebug(ex, "Could not tell {ConnectionId} why it was refused", Context.ConnectionId); }

            Context.Abort();
        }
    }

    /// <summary>Does nothing else: any work lands inside the round trip being measured.</summary>
    public long EchoClock()
    {
        // Only a registered screen has any use for the clock, and gating it keeps an unauthenticated
        // peer from using the hub as a timing oracle before it has proven anything.
        if (!_callback.IsAuthenticated(Context.ConnectionId))
        {
            _logger.LogWarning("Dropped connection {ConnectionId}: it asked for the clock before registering", Context.ConnectionId);
            Context.Abort();
            return 0;
        }

        return DateTime.UtcNow.Ticks;
    }

    public Task ReceiveStateAsync(string envelopeJson)
    {
        // A state report drives the host's playback clock, so a forged one is exactly the spoof this
        // guards against: verify or drop the connection.
        if (!_callback.TryAcceptState(Context.ConnectionId, envelopeJson))
        {
            _logger.LogWarning("Dropped connection {ConnectionId}: its state report was refused", Context.ConnectionId);
            Context.Abort();
        }

        return Task.CompletedTask;
    }
}
