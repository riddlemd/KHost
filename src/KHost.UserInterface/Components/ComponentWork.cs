using Microsoft.Extensions.Logging;

namespace KHost.UserInterface.Components;

/// <summary>Work a component starts from a broker or timer handler, which has nothing to await
/// it with.</summary>
public static class ComponentWork
{
    /// <summary>Lets <paramref name="work"/> run on and logs it if it fails. A discarded task's
    /// failure reaches nobody: the panel goes on showing what it read last, and the log says
    /// nothing about why.</summary>
    public static void LogFailures(this Task work, ILogger logger)
        => _ = LogFailuresAsync(work, logger);

    private static async Task LogFailuresAsync(Task work, ILogger logger)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // Leaving the page cancels its reads; that is not a failure.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A background refresh failed");
        }
    }
}
