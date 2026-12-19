namespace KHost.Domain.Services;

public sealed class MediaFolderWalker : IMediaFolderWalker
{
    public async Task<MediaFolderWalk> WalkAsync(
        IReadOnlyList<string> folders,
        IReadOnlySet<string> extensions,
        Action<int> onFound,
        CancellationToken cancellationToken)
    {
        var files = new List<string>();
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
                // thread and is abandoned on cancel rather than waited for.
                var (here, below) = await Task.Run(() => List(folder, extensions)).WaitAsync(cancellationToken);

                files.AddRange(here);
                foreach (var subfolder in below)
                    pending.Enqueue(subfolder);

                onFound(files.Count);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable++;
            }
        }

        return new MediaFolderWalk(files, unreadable);
    }

    /// <remarks>Both listings are taken before either is kept, so a folder that fails half way
    /// adds nothing and is counted once.</remarks>
    private static (List<string> Files, List<string> Subfolders) List(string folder, IReadOnlySet<string> extensions)
    {
        var here = Directory.GetFiles(folder).Where(f => extensions.Contains(Path.GetExtension(f))).ToList();
        var below = new DirectoryInfo(folder).GetDirectories()
            .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .Select(d => d.FullName)
            .ToList();

        return (here, below);
    }
}
