namespace KHost.Domain.Services;

public sealed class MediaFolderWalker : IMediaFolderWalker
{
    private readonly Func<string, FolderEntries> _read;

    public MediaFolderWalker()
        : this(FolderEntries.Read)
    {
    }

    /// <param name="read">How a folder is read; a test counts or fakes the reads here.</param>
    internal MediaFolderWalker(Func<string, FolderEntries> read) => _read = read;

    public async Task<MediaFolderWalk> WalkAsync(
        IReadOnlyList<string> folders,
        IReadOnlySet<string> extensions,
        Action<int> onFound,
        CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var listings = new List<IReadOnlyList<string>>();
        var unreadable = 0;
        var pending = new Queue<string>(folders);

        // Folder by folder rather than one recursive enumeration, which throws at the first
        // folder it cannot list and loses everything queued after it.
        while (pending.TryDequeue(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                // A listing on a dropped or slow share can hang for minutes: it runs off this
                // thread and is abandoned on cancel rather than waited for. One read gives both the
                // files and the subfolders, so a folder that fails half way adds nothing and is
                // counted once.
                var entries = await Task.Run(() => _read(folder)).WaitAsync(cancellationToken);

                files.AddRange(entries.Files.Where(f => extensions.Contains(Path.GetExtension(f))));
                listings.Add(entries.Files);
                foreach (var subfolder in entries.Subfolders)
                    pending.Enqueue(subfolder);

                onFound(files.Count);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable++;
            }
        }

        return new MediaFolderWalk(files, unreadable, listings);
    }
}
