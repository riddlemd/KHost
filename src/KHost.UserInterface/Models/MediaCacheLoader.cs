using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UserInterface.Models;

/// <summary>Reads a set of media rows into a lookup keyed by id, so both queue panels look a
/// performance's song up by <c>TryGetValue</c> rather than a linear scan per row.</summary>
public static class MediaCacheLoader
{
    /// <summary>One read for every id, however many rows share one.</summary>
    /// <remarks>An id with no row maps to null, so a caller's missing-media fallback fires either way.</remarks>
    public static async Task<Dictionary<Guid, Media?>> ReadByIdAsync(IMediaService mediaService, IEnumerable<Guid> ids)
    {
        var distinctIds = ids.Distinct().ToList();
        if (distinctIds.Count == 0)
            return [];

        var found = (await mediaService.ReadManyAsync(distinctIds)).ToDictionary(m => m.Id);

        return distinctIds.ToDictionary(id => id, id => found.GetValueOrDefault(id));
    }
}
