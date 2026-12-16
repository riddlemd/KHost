namespace KHost.LocalScreen;

/// <summary>Whether a page whose renderer died is loaded again: a few times, but never in a tight
/// loop all night for a page that dies every time it loads.</summary>
internal sealed class PageCrashReloads(TimeProvider time)
{
    /// <summary>Reloads allowed within <see cref="Window"/>.</summary>
    internal const int MaxPerMinute = 3;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<DateTimeOffset> _recent = new();

    /// <summary>True to load the page again now; false when it has already been reloaded
    /// <see cref="MaxPerMinute"/> times in the last minute.</summary>
    public bool TryTake()
    {
        var now = time.GetUtcNow();
        while (_recent.Count > 0 && now - _recent.Peek() > Window) _recent.Dequeue();

        if (_recent.Count >= MaxPerMinute) return false;

        _recent.Enqueue(now);
        return true;
    }
}
