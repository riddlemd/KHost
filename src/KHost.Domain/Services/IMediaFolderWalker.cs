namespace KHost.Domain.Services;

/// <summary>Lists the songs below some folders for the importer. Host-only: a plugin never walks the
/// host's folders.</summary>
public interface IMediaFolderWalker
{
    /// <summary>Every file at any depth below <paramref name="folders"/> whose extension is in
    /// <paramref name="extensions"/>. A folder that cannot be read is skipped and counted, and the walk
    /// carries on past it.</summary>
    /// <param name="onFound">Told the running total after each folder is listed.</param>
    /// <param name="cancellationToken">Stops the walk at once, even while a folder listing is still
    /// waiting on a network drive.</param>
    /// <exception cref="OperationCanceledException">The walk was canceled.</exception>
    Task<MediaFolderWalk> WalkAsync(
        IReadOnlyList<string> folders,
        IReadOnlySet<string> extensions,
        Action<int> onFound,
        CancellationToken cancellationToken);
}

/// <param name="UnreadableFolders">How many folders the walk could not list.</param>
/// <param name="Listings">Every file of each folder the walk read, whatever its extension, one list per
/// folder: the run pairs audio with graphics against these rather than reading the folders again. None
/// when the walker kept no listings.</param>
public sealed record MediaFolderWalk(
    IReadOnlyList<string> Files,
    int UnreadableFolders,
    IReadOnlyList<IReadOnlyList<string>>? Listings = null);
