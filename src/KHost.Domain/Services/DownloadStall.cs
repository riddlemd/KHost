namespace KHost.Domain.Services;

/// <summary>Reads a download's body with a limit on the time between bytes, not on the whole download.</summary>
/// <remarks>HTTP/1.1 has no keep-alive ping, so a link that dies without closing (wifi gone with the
/// interface still up, a router reboot) would otherwise leave a read waiting for ever.</remarks>
internal static class DownloadStall
{
    /// <summary>How long a download may receive nothing before it is given up.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>One read of <paramref name="source"/> that fails with a plain line naming
    /// <paramref name="host"/> when nothing arrives within <paramref name="stallTimeout"/>; the
    /// caller's own cancellation still surfaces as a cancellation.</summary>
    public static async ValueTask<int> ReadAsync(
        Stream source, Memory<byte> buffer, string host, TimeSpan stallTimeout, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(stallTimeout);

        try
        {
            return await source.ReadAsync(buffer, stall.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The download from {host} stopped sending data, so it was stopped. Check this computer is online, then try again.");
        }
    }
}
