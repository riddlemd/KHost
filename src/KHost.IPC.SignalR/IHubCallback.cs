namespace KHost.IPC.SignalR;

internal interface IHubCallback
{
    void OnScreenDisconnected(string connectionId);

    /// <summary>Reserves a connection slot before the hub accepts it; false once the cap is hit.</summary>
    /// <param name="connectionId">The connection asking.</param>
    /// <param name="isLoopback">It comes from this machine, where the screen runs: always admitted,
    /// so devices on the venue network filling the cap can never lock the real screen out.</param>
    /// <param name="abort">Drops the connection; called when it has not registered in time.</param>
    bool TryAcquireConnectionSlot(string connectionId, bool isLoopback, Action abort);

    /// <summary>Idempotent: safe for a connection whose slot was never acquired, e.g. one rejected.</summary>
    void ReleaseConnectionSlot(string connectionId);

    /// <summary>Opens a session and returns the nonce the screen must sign every message with.</summary>
    string BeginSession(string connectionId);

    /// <summary>Verifies a signed registration and registers the screen on success.</summary>
    /// <returns>Null on success; otherwise why it was refused, so the caller can tell the screen
    /// before dropping it — a refusal reads as a lost connection to a screen told nothing.</returns>
    /// <remarks>Refuses for: no key, a bad MAC, a stale sequence, or the screen cap.</remarks>
    string? TryRegisterScreen(string connectionId, string? hostAddress, string envelopeJson);

    /// <summary>Verifies a signed state message and dispatches it on success.</summary>
    /// <remarks>False refuses it: not yet authenticated, a bad MAC, or a stale sequence.</remarks>
    bool TryAcceptState(string connectionId, string envelopeJson);

    /// <summary>Whether the connection finished the signed handshake, gating everything else.</summary>
    bool IsAuthenticated(string connectionId);
}
