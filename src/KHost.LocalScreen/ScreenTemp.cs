namespace KHost.LocalScreen;

/// <summary>Where the screen keeps its per-run page and its Chromium profiles.</summary>
/// <remarks>On Linux the system temp folder is the shared /tmp, where another account could read
/// the profile, plant its own preload.js beside the page, or own the folder first so this screen
/// cannot write there at all. Windows and macOS already give each user a private temp folder.</remarks>
internal static class ScreenTemp
{
    private const string FolderName = "khost-screen";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>This machine's folder; see <see cref="Root"/>.</summary>
    public static string Current { get; } = Root(
        OperatingSystem.IsLinux(),
        Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.GetTempPath());

    /// <summary>On Linux the user's runtime folder (<c>$XDG_RUNTIME_DIR</c>, private to them), else
    /// their cache folder; elsewhere the user's own temp folder, as before.</summary>
    internal static string Root(bool isLinux, Func<string, string?> environment, string home, string tempPath)
    {
        if (!isLinux) return Path.Combine(tempPath, FolderName);

        if (environment("XDG_RUNTIME_DIR") is { Length: > 0 } runtime)
            return Path.Combine(runtime, FolderName);

        var cache = environment("XDG_CACHE_HOME") is { Length: > 0 } cacheHome ? cacheHome : Path.Combine(home, ".cache");
        return Path.Combine(cache, FolderName);
    }

    /// <summary>Creates <paramref name="path"/> and any folder above it; on Linux, readable by the user alone.</summary>
    internal static void CreateFolder(string path, bool isLinux)
    {
        if (isLinux && !OperatingSystem.IsWindows())
        {
            // Each missing folder in turn: CreateDirectory gives the mode to the last one only.
            var missing = new Stack<string>();
            for (var folder = Path.GetFullPath(path); !Directory.Exists(folder); folder = Path.GetDirectoryName(folder)!)
                missing.Push(folder);

            while (missing.TryPop(out var folder))
                Directory.CreateDirectory(folder, OwnerOnly);
        }
        else
            Directory.CreateDirectory(path);
    }

    /// <inheritdoc cref="CreateFolder(string, bool)"/>
    public static void CreateFolder(string path) => CreateFolder(path, OperatingSystem.IsLinux());
}
