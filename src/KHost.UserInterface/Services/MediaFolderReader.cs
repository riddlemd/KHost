namespace KHost.UserInterface.Services;

public sealed class MediaFolderReader : IMediaFolderReader
{
    public Task<bool> ExistsAsync(string path) => Task.Run(() => Directory.Exists(path));

    public Task<MediaFolderListing> ReadAsync(string path, IReadOnlySet<string> extensions) => Task.Run(() =>
    {
        var folders = Directory.GetDirectories(path)
            .Select(d => new MediaFolderItem(d, 0, Directory.GetLastWriteTime(d)))
            .ToList();

        var files = Directory.GetFiles(path)
            .Where(f => extensions.Contains(Path.GetExtension(f)))
            .Select(f =>
            {
                var info = new FileInfo(f);
                return new MediaFolderItem(f, info.Length, info.LastWriteTime);
            })
            .ToList();

        return new MediaFolderListing(folders, files);
    });

    public Task<IReadOnlyDictionary<string, int>> CountFilesAsync(
        IReadOnlyList<string> folders, IReadOnlySet<string> extensions, CancellationToken cancellationToken)
        => Task.Run<IReadOnlyDictionary<string, int>>(() =>
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var folder in folders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    counts[folder] = Directory.EnumerateFiles(folder).Count(f => extensions.Contains(Path.GetExtension(f)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return counts;
        }, cancellationToken);

    public Task<MediaFolderWalk> ReadFilesBelowAsync(IReadOnlyList<string> folders, IReadOnlySet<string> extensions)
        => Task.Run(() =>
        {
            var files = new List<string>();
            var unreadable = 0;
            var pending = new Queue<string>(folders);

            // Folder by folder rather than one recursive enumeration, which throws at the first
            // folder it cannot list and loses everything queued after it.
            while (pending.TryDequeue(out var folder))
            {
                try
                {
                    // Both listings are taken before either is kept, so a folder that fails half
                    // way adds nothing and is counted once.
                    var here = Directory.GetFiles(folder).Where(f => extensions.Contains(Path.GetExtension(f))).ToList();
                    var below = new DirectoryInfo(folder).GetDirectories()
                        .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        .Select(d => d.FullName)
                        .ToList();

                    files.AddRange(here);
                    foreach (var subfolder in below)
                        pending.Enqueue(subfolder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unreadable++;
                }
            }

            return new MediaFolderWalk(files, unreadable);
        });
}
