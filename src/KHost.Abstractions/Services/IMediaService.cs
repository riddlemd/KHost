using KHost.Abstractions.Models;

namespace KHost.Abstractions.Services;

/// <summary>The media library: every song, break-music track, ad clip and still the host can play.
/// </summary>
/// <remarks>A plugin may take it to read or edit library rows. To add a file it has downloaded, use
/// <see cref="IMediaAcquisitionService"/> instead, which keeps the row and its download entry
/// together. Deleting a row also takes it out of every queue it waits in; performances already sung
/// keep their reference to it. A host singleton, callable from any thread. Every create, update and
/// delete announces <see cref="KHost.Abstractions.Messaging.Messages.MediaLibraryChanged"/>.</remarks>
public interface IMediaService : IRepositoryService<Media>
{
    /// <summary>Listing and search reaching past karaoke; the plain overloads answer songs alone.</summary>
    /// <param name="pageNumber">1-based page to read; below 1 reads page 1.</param>
    /// <param name="pageSize">Rows per page; below 1 uses the default page size.</param>
    /// <param name="sort">One of <c>title</c> (default), <c>artist</c>, <c>format</c>,
    /// <c>dateAdded</c>, <c>status</c>, <c>duration</c>; null or unknown uses the default order.</param>
    /// <param name="options">Which types and statuses to include; null answers songs alone, as the
    /// plain overloads do.</param>
    Task<PaginatedResult<Media>> ReadAllAsync(int pageNumber, int pageSize, SortDescriptor? sort, MediaSearchOptions? options);

    /// <summary>Rows matching <paramref name="query"/>, filtered by <paramref name="options"/>.</summary>
    /// <remarks>Matches title and artist together, reading a stylised spelling as its plain form
    /// ("pink" finds "P!nk"). With no sort, a query may come back ranked by how well each row
    /// matches rather than in title order; a sort replaces that ranking. The plain
    /// <c>SearchAsync</c> overloads search the same way with null options, so they answer songs
    /// alone.</remarks>
    /// <param name="query">Text to match; null, empty or whitespace matches every row.</param>
    /// <param name="pageNumber">1-based page to read; below 1 reads page 1.</param>
    /// <param name="pageSize">Rows per page; below 1 uses the default page size.</param>
    /// <param name="sort">As for <see cref="ReadAllAsync(int, int, SortDescriptor?, MediaSearchOptions?)"/>;
    /// null keeps the ranking.</param>
    /// <param name="options">Which types and statuses to include; null answers songs alone, as the
    /// plain overloads do.</param>
    Task<PaginatedResult<Media>> SearchAsync(string query, int pageNumber, int pageSize, SortDescriptor? sort, MediaSearchOptions? options);

    /// <summary>Every row of these types, unpaged and title-ordered, which is what a picker needs.</summary>
    Task<IReadOnlyList<Media>> ReadAllByTypesAsync(params MediaType[] types);

    /// <summary>The rows with these ids, read together: a list of queued songs costs one query.</summary>
    /// <returns>Every row found, each once, in no particular order; an id with no row is left out.</returns>
    /// <remarks>The host answers in one query. This body reads one row at a time, so an
    /// implementation written before the member existed still answers.</remarks>
    async Task<IReadOnlyList<Media>> ReadManyAsync(IEnumerable<Guid> ids)
    {
        var rows = await Task.WhenAll(ids.Distinct().Select(ReadAsync));

        return [.. rows.OfType<Media>()];
    }
}
