namespace KHost.Abstractions.Models;

/// <summary>What reading a cache key found.</summary>
/// <remarks>Values are pinned: a plugin compiles them in as numbers, so a new member goes at the end.</remarks>
public enum CacheEntryStatus
{
    /// <summary>Nothing is saved under the key.</summary>
    Missing = 0,

    /// <summary>What is saved was read back.</summary>
    Loaded = 1,

    /// <summary>Something is saved but could not be read back (damaged, cut short, of another shape,
    /// or the file could not be opened). Saving over it loses it.</summary>
    Unreadable = 2,
}

/// <summary>What is saved under a cache key, and whether it could be read.</summary>
/// <param name="Status">Whether anything was saved and whether it read back.</param>
/// <param name="Value">What was read; the default of <typeparamref name="T"/> unless
/// <paramref name="Status"/> is <see cref="CacheEntryStatus.Loaded"/>.</param>
public sealed record CacheEntry<T>(CacheEntryStatus Status, T? Value);
