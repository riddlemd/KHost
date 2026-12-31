namespace KHost.Domain.Services;

/// <summary>Runs a move, replace or delete again when Windows briefly refuses it because something
/// else has a file in it open for a moment.</summary>
/// <remarks>
/// <para>Windows will not rename, replace or delete a file another process holds open, and on a
/// venue PC something usually does for a fraction of a second after a file is written: Defender
/// scanning it, the search indexer, a backup client. The refusal is an <see cref="IOException"/>
/// (a sharing violation) or an <see cref="UnauthorizedAccessException"/>, and it clears on its
/// own. macOS and Linux let a held file be renamed or unlinked, so a refusal there is no hold and is
/// thrown at once.</para>
/// <para>A missing file or folder is not a hold and is thrown at once: waiting will not bring it
/// back. Nor is a full disk, which no wait clears. After the last try the refusal is thrown as it
/// came, for the caller's own handling.</para>
/// <para>A whole-file save goes through <see cref="WholeFiles"/>, which retries its move here.</para>
/// </remarks>
public static class BriefFileHolds
{
    /// <summary>Tries in all, the first included. With <see cref="FirstWait"/> growing by one step
    /// each time, the last try is about 1.4 s after the first.</summary>
    public const int Attempts = 8;

    /// <summary>The wait before the second try; each later wait is one more of these.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromMilliseconds(50);

    /// <summary>Runs <paramref name="operation"/>, trying again over a held file.</summary>
    /// <param name="wait">How to wait between tries; tests pass one that does not sleep.</param>
    public static void Retry(Action operation, Action<TimeSpan>? wait = null)
    {
        wait ??= Thread.Sleep;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception ex) when (attempt < Attempts && IsHold(ex))
            {
                wait(FirstWait * attempt);
            }
        }
    }

    /// <inheritdoc cref="Retry(Action, Action{TimeSpan}?)"/>
    public static Task RetryAsync(Action operation, Func<TimeSpan, Task>? wait = null)
        => RetryAsync(() =>
        {
            operation();
            return Task.FromResult(true);
        }, wait);

    /// <summary>Runs <paramref name="operation"/>, an asynchronous one, trying again over a held file,
    /// and hands back what it answered.</summary>
    /// <param name="wait">How to wait between tries; tests pass one that does not wait.</param>
    public static async Task<T> RetryAsync<T>(Func<Task<T>> operation, Func<TimeSpan, Task>? wait = null)
    {
        wait ??= static delay => Task.Delay(delay);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (Exception ex) when (attempt < Attempts && IsHold(ex))
            {
                await wait(FirstWait * attempt);
            }
        }
    }

    /// <summary>Set by a test to have refusals judged as on Windows (true) or as anywhere else (false),
    /// wherever it runs; null judges by the OS it runs on. Async-local, so it reaches only the code that
    /// test calls.</summary>
    internal static readonly AsyncLocal<bool?> AsOnWindows = new();

    // Windows' ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL, as an IOException's HResult carries them.
    private const int DiskFull = unchecked((int)0x80070070);
    private const int HandleDiskFull = unchecked((int)0x80070027);

    /// <summary>Whether a refusal could be a brief hold, rather than a path that is not there or a
    /// disk with no room.</summary>
    internal static bool IsHold(Exception ex)
        => (AsOnWindows.Value ?? OperatingSystem.IsWindows())
           && (ex is UnauthorizedAccessException
               || ex is IOException { HResult: not (DiskFull or HandleDiskFull) }
                   and not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException);
}
