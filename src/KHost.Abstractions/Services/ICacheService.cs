using KHost.Abstractions.Models;

namespace KHost.Abstractions.Services;

/// <summary>Keeps small state that outlives a restart but does not belong in the database, such as
/// the queue and the selected venue.</summary>
/// <remarks>Host-owned. A plugin can reach it, but keys are one namespace shared with the host's
/// own state, so a plugin key can overwrite the host's; a plugin's settings and secrets belong on
/// <see cref="IPluginContext"/> instead. Values are serialised, so store plain data; one that does
/// not survive the round trip loads as the default. A host singleton, callable from any thread.
/// Announces nothing.</remarks>
public interface ICacheService
{
    /// <summary>Reads back what was saved under <paramref name="key"/>.</summary>
    /// <returns>The default of <typeparamref name="T"/> when nothing is saved, or when what is saved
    /// cannot be read back as <typeparamref name="T"/>; the failure is logged, never thrown.</returns>
    Task<T?> LoadAsync<T>(string key);

    /// <summary>Reads back what was saved under <paramref name="key"/>, telling nothing saved apart
    /// from something saved that could not be read.</summary>
    /// <remarks>For a caller that reads, changes and saves back: on
    /// <see cref="CacheEntryStatus.Unreadable"/> it should not save, or the damaged copy (which a
    /// person may still recover) is replaced. The failure is logged, never thrown. The default body,
    /// there so an existing implementation (a plugin's test double) still compiles, cannot tell the
    /// two apart and answers <see cref="CacheEntryStatus.Missing"/> for both; the host's own
    /// implementation tells them apart.</remarks>
    async Task<CacheEntry<T>> LoadEntryAsync<T>(string key)
        => await LoadAsync<T>(key) is { } value
            ? new CacheEntry<T>(CacheEntryStatus.Loaded, value)
            : new CacheEntry<T>(CacheEntryStatus.Missing, default);

    /// <summary>Replaces what is saved under <paramref name="key"/>.</summary>
    /// <remarks>A failed write is logged and swallowed, so a caller cannot tell it failed.</remarks>
    Task SaveAsync<T>(string key, T state);
}
