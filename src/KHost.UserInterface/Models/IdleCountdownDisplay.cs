namespace KHost.UserInterface.Models;

/// <summary>Writes the time a singer with no songs has left before the venue's rule takes them out of
/// the queue (the queue row's hourglass).</summary>
public static class IdleCountdownDisplay
{
    /// <summary>The last stretch, drawn red so the host notices in time to pin them.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(2);

    /// <summary>Whole minutes, rounded up so nobody looks safer than they are, then "&lt;1m".</summary>
    public static string Format(TimeSpan left)
        => left < TimeSpan.FromMinutes(1) ? "<1m" : $"{(int)Math.Ceiling(left.TotalMinutes)}m";

    /// <summary>The hover text: when, what stops it, and how the host keeps them.</summary>
    public static string Describe(TimeSpan left)
    {
        var minutes = (int)Math.Ceiling(left.TotalMinutes);
        var when = left < TimeSpan.FromMinutes(1) ? "in under a minute"
            : minutes == 1 ? "in about 1 minute"
            : $"in about {minutes} minutes";

        return $"Leaves the queue {when} unless they queue a song. Pin them to keep them.";
    }

    public static bool IsSoon(TimeSpan left) => left <= Soon;
}
