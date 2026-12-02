using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UnitTests.UserInterface;

/// <summary>Stubs for the name-only playlist reads the venue dialog's pickers make.</summary>
internal static class PlaylistServiceStubs
{
    /// <summary>Answers <see cref="IMediaPoolService.ReadAllWithoutEntriesAsync"/> with
    /// <paramref name="pools"/> for any purpose and venue.</summary>
    public static void ListsPools(this IMediaPoolService service, params MediaPool[] pools)
        => service.ReadAllWithoutEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>())
            .Returns((IReadOnlyList<MediaPool>)[.. pools]);

    /// <summary>Answers <see cref="IVisualisationPlaylistService.ReadAllWithoutEntriesAsync"/> with
    /// <paramref name="playlists"/>.</summary>
    public static void ListsPlaylists(this IVisualisationPlaylistService service, params VisualisationPlaylist[] playlists)
        => service.ReadAllWithoutEntriesAsync().Returns((IReadOnlyList<VisualisationPlaylist>)[.. playlists]);
}
