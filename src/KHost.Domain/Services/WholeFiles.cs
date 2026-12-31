using System.Text;

namespace KHost.Domain.Services;

/// <summary>Saves a file whole: written under a temporary name beside it, flushed to disk, then moved
/// over it, so a reader never sees half a file and a crash or a power cut leaves the last whole copy.</summary>
/// <remarks>
/// <para>The one copy of that routine; every file KHost saves whole goes through it.</para>
/// <para>The move is retried over a brief hold on Windows (<see cref="BriefFileHolds"/>): a virus scan
/// or the indexer opening the file a moment after it was written. Elsewhere a refusal is thrown at once.</para>
/// <para>On any failure (the write, the flush, the move, a cancel) the temporary file is deleted and the
/// original exception thrown as it came, with the file as it was. The temporary name is new for each
/// save (<c>&lt;file&gt;.&lt;guid&gt;.tmp</c>), so two saves of one file never write into each other's.</para>
/// <para>The async saves wait between tries without holding a thread. The sync ones sleep, so they are
/// for threads nobody waits on (a timer's, startup, closing), never the console's.</para>
/// </remarks>
public static class WholeFiles
{
    /// <summary>Saves <paramref name="content"/> as the whole of <paramref name="path"/>, making its folder
    /// if it has none.</summary>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not wait.</param>
    public static Task SaveAsync(string path, ReadOnlyMemory<byte> content, Func<TimeSpan, Task>? wait = null,
        CancellationToken cancellationToken = default)
        => SaveAsync(path, (stream, token) => stream.WriteAsync(content, token).AsTask(), null, wait, cancellationToken);

    /// <summary>Saves <paramref name="text"/> as the whole of <paramref name="path"/>, in UTF-8 with no
    /// byte order mark (as <see cref="File.WriteAllText(string, string?)"/> writes it).</summary>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not wait.</param>
    public static Task SaveTextAsync(string path, string text, Func<TimeSpan, Task>? wait = null,
        CancellationToken cancellationToken = default)
        => SaveAsync(path, Encoding.UTF8.GetBytes(text), wait, cancellationToken);

    /// <summary>Saves what <paramref name="write"/> writes as the whole of <paramref name="path"/>.</summary>
    /// <param name="write">Writes the content into the temporary file; it neither flushes nor closes it.</param>
    /// <param name="createTemporary">Creates the temporary file, new, for writing (e.g.
    /// <c>OwnerOnlyFiles.Create</c>, so the file is owner-only from the moment it exists and keeps that
    /// mode through the move); null for a plain one.</param>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not wait.</param>
    public static async Task SaveAsync(string path, Func<Stream, CancellationToken, Task> write,
        Func<string, FileStream>? createTemporary = null, Func<TimeSpan, Task>? wait = null,
        CancellationToken cancellationToken = default)
    {
        var temporary = TemporaryFor(path);

        try
        {
            CreateFolderFor(path);

            await using (var stream = (createTemporary ?? CreateAsyncTemporary)(temporary))
            {
                await write(stream, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            await BriefFileHolds.RetryAsync(() => File.Move(temporary, path, overwrite: true), wait);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Saves <paramref name="text"/> as the whole of <paramref name="path"/>, as
    /// <see cref="SaveTextAsync"/> does, sleeping between tries over a hold.</summary>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not sleep.</param>
    public static void SaveText(string path, string text, Action<TimeSpan>? wait = null)
        => Save(path, stream => stream.Write(Encoding.UTF8.GetBytes(text)), null, wait);

    /// <summary>Saves what <paramref name="write"/> writes as the whole of <paramref name="path"/>,
    /// sleeping between tries over a hold.</summary>
    /// <param name="write">Writes the content into the temporary file; it neither flushes nor closes it.</param>
    /// <param name="createTemporary">Creates the temporary file, new, for writing; null for a plain one.</param>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not sleep.</param>
    public static void Save(string path, Action<Stream> write, Func<string, FileStream>? createTemporary = null,
        Action<TimeSpan>? wait = null)
    {
        var temporary = TemporaryFor(path);

        try
        {
            CreateFolderFor(path);

            using (var stream = (createTemporary ?? CreateTemporary)(temporary))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            BriefFileHolds.Retry(() => File.Move(temporary, path, overwrite: true), wait);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Moves a file already written beside <paramref name="target"/> over it, retried over a
    /// brief hold on Windows.</summary>
    /// <remarks>For a file something else wrote (ffmpeg's playlist, an unpacked program). A failure
    /// leaves <paramref name="source"/> where it is: it is the caller's.</remarks>
    /// <param name="wait">How to wait between tries over a hold; tests pass one that does not wait.</param>
    public static Task ReplaceAsync(string source, string target, Func<TimeSpan, Task>? wait = null)
        => BriefFileHolds.RetryAsync(() => File.Move(source, target, overwrite: true), wait);

    /// <summary>The temporary file a save of <paramref name="path"/> writes: beside it, so the move
    /// never crosses a volume, and named for it, so a leftover says whose it was.</summary>
    internal static string TemporaryFor(string path) => $"{path}.{Guid.NewGuid():N}.tmp";

    private static void CreateFolderFor(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
    }

    private static FileStream CreateTemporary(string temporary)
        => new(temporary, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None });

    private static FileStream CreateAsyncTemporary(string temporary)
        => new(temporary, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        });

    /// <summary>Deletes a save's temporary file after a failure, never throwing over the failure itself.</summary>
    private static void TryDelete(string temporary)
    {
        try { File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a leftover, named for its file */ }
    }
}
