using KHost.Abstractions.Models;

namespace KHost.Abstractions.Services;

/// <summary>The host's playlists for break music and ads, and the pick of what plays next from one.
/// </summary>
/// <remarks>Host-owned; a plugin may take it to read or pick from a playlist and has nothing to
/// implement. A host singleton, callable from any thread. Every create, update, delete and entry
/// replacement announces <see cref="KHost.Abstractions.Messaging.Messages.MediaPoolsChanged"/>.
/// <para>The inherited <c>UpdateAsync</c> writes the pool's own fields only: it keeps the stored
/// <see cref="MediaPool.VenueId"/> and ignores <see cref="MediaPool.Entries"/> (save those with
/// <see cref="ReplaceEntriesAsync"/>). The inherited <c>DeleteAsync</c> throws
/// <see cref="KHost.Abstractions.Exceptions.KHostException"/> with reference code
/// <c>KH-PLAYLIST-IN-USE</c> while another playlist contains this one, and deletes nothing then;
/// otherwise it also clears the pool from the venues and hosts' picks that named it.</para>
/// </remarks>
public interface IMediaPoolService : IRepositoryService<MediaPool>
{
    /// <summary>The pool with its entries loaded. The inherited read leaves them empty.</summary>
    /// <returns>Null when no pool has that id.</returns>
    Task<MediaPool?> ReadWithEntriesAsync(Guid id);

    /// <summary>Every pool of <paramref name="purpose"/> open to <paramref name="venueId"/>, with its
    /// entries.</summary>
    /// <remarks>A pool belonging to every venue is always included; a null
    /// <paramref name="venueId"/> gets only those.</remarks>
    Task<IReadOnlyList<MediaPool>> ReadAllWithEntriesAsync(PoolPurpose purpose, Guid? venueId);

    /// <summary>The same pools as <see cref="ReadAllWithEntriesAsync"/>, without reading their
    /// entries: what a list of names needs.</summary>
    /// <remarks>The host reads no entries and orders by name. This body answers through
    /// <see cref="ReadAllWithEntriesAsync"/>, entries and all, so an implementation written before
    /// the member existed still answers.</remarks>
    Task<IReadOnlyList<MediaPool>> ReadAllWithoutEntriesAsync(PoolPurpose purpose, Guid? venueId)
        => ReadAllWithEntriesAsync(purpose, venueId);

    /// <summary>Replaces a pool's entries; refused if the result lets the pool reach itself.</summary>
    /// <returns>False when the pool does not exist or the entries would close a loop through nested
    /// pools; nothing is saved then.</returns>
    /// <remarks>A saved change starts the pool's selection over, as <see cref="ResetSelection"/>
    /// does.</remarks>
    Task<bool> ReplaceEntriesAsync(Guid poolId, IReadOnlyList<MediaPoolEntry> entries);

    /// <summary>Next entry, or null if nothing is playable; advances the cursor and history.</summary>
    /// <remarks>Follows the pool's selection mode and no-repeat rule, descending into nested pools
    /// open to <paramref name="venueId"/>. The returned entry names a media row, never a nested
    /// pool. The cursor and history are not kept across a restart.</remarks>
    Task<MediaPoolEntry?> SelectNextAsync(Guid poolId, Guid? venueId);

    /// <summary>Forgets a pool's cursor and history: what a host expects "start over" to do.</summary>
    void ResetSelection(Guid poolId);

    /// <summary>Pools whose name matches <paramref name="query"/>, filtered by
    /// <paramref name="options"/>. Entries are not loaded.</summary>
    /// <remarks>The plain <c>SearchAsync</c> overloads search the same way with null options.</remarks>
    /// <param name="query">Text to match against the name; null, empty or whitespace matches every pool.</param>
    /// <param name="pageNumber">1-based page to read; below 1 reads page 1.</param>
    /// <param name="pageSize">Rows per page; below 1 uses the default page size.</param>
    /// <param name="sort">One of <c>name</c> (default) or <c>purpose</c>; null or unknown uses the
    /// default order.</param>
    /// <param name="options">Null applies no extra filter; see <see cref="MediaPoolSearchOptions"/>
    /// for the purpose and venue it can narrow to.</param>
    Task<PaginatedResult<MediaPool>> SearchAsync(string query, int pageNumber, int pageSize, SortDescriptor? sort, MediaPoolSearchOptions? options);
}
