namespace KHost.Common.Storage;

/// <summary>Where KHost keeps what it writes: the library database, settings, logs, plugins and screen keys.</summary>
/// <remarks>Never inside the app's own folder where an installer owns it. On macOS the executable sits inside a signed
/// <c>KHost.app</c>, so the data lives in <c>~/Library/Application Support/KHost</c>. On Windows the installer owns
/// <c>%LocalAppData%\KHost.App</c> (Velopack replaces it on install and update and deletes it on uninstall), so the
/// data lives in <c>%LocalAppData%\KHost</c>, beside the plugins' own, where no install, update or uninstall reaches.
/// On Linux it stays beside the executable. <c>KHOST_DATA_ROOT</c> overrides all of them, e.g. to keep a test run's data apart.</remarks>
public static class AppPaths
{
    /// <summary>The environment variable that overrides <see cref="DataRoot"/>.</summary>
    public const string OverrideVariable = "KHOST_DATA_ROOT";

    /// <summary>The folder KHost's data lives in; created on first use.</summary>
    public static string DataRoot { get; } = Create(Resolve(
        Environment.GetEnvironmentVariable(OverrideVariable),
        OperatingSystem.IsMacOS(),
        OperatingSystem.IsWindows(),
        AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    /// <summary>Settings, the database, screen keys and other state that outlives a run.</summary>
    public static string Cache => Path.Combine(DataRoot, "cache");

    /// <summary>The host's and the screens' log files.</summary>
    public static string Logs => Path.Combine(DataRoot, "logs");

    /// <summary>Picks the data folder for an OS, an executable folder, a home folder and the local app data folder.</summary>
    /// <param name="overrideRoot">The <see cref="OverrideVariable"/> value, if set.</param>
    /// <param name="isMacOS">Whether this is macOS.</param>
    /// <param name="isWindows">Whether this is Windows.</param>
    /// <param name="baseDirectory">The executable's folder.</param>
    /// <param name="home">The user's home folder.</param>
    /// <param name="localAppData">Windows' <c>%LocalAppData%</c>.</param>
    /// <returns>The folder, not yet created.</returns>
    public static string Resolve(string? overrideRoot, bool isMacOS, bool isWindows, string baseDirectory, string home, string localAppData)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return Path.GetFullPath(overrideRoot);
        if (isMacOS) return Path.Combine(home, "Library", "Application Support", "KHost");
        return isWindows ? Path.Combine(localAppData, "KHost") : baseDirectory;
    }

    // MIGRATION: Resolve without the Windows argument (callers built against an older KHost.Common) -> the six-argument Resolve; remove at contracts 2.0
    /// <summary>Picks the data folder for an OS, an executable folder and a home folder, as before Windows moved out
    /// of the app folder: Windows resolves as Linux does here.</summary>
    /// <remarks>Kept for callers built against an older KHost.Common; <see cref="DataRoot"/> uses the overload that
    /// knows Windows.</remarks>
    /// <param name="overrideRoot">The <see cref="OverrideVariable"/> value, if set.</param>
    /// <param name="isMacOS">Whether this is macOS.</param>
    /// <param name="baseDirectory">The executable's folder.</param>
    /// <param name="home">The user's home folder.</param>
    /// <returns>The folder, not yet created.</returns>
    public static string Resolve(string? overrideRoot, bool isMacOS, string baseDirectory, string home)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return Path.GetFullPath(overrideRoot);
        return isMacOS ? Path.Combine(home, "Library", "Application Support", "KHost") : baseDirectory;
    }

    // MIGRATION: Windows data beside the executable (builds before 2.0) -> DataRoot; remove when no supported update path starts before 2.0.0,
    //   with its call in Program.cs
    /// <summary>Copies a build's data from beside its executable into a new <paramref name="dataRoot"/>, once.</summary>
    /// <remarks>Only while <paramref name="dataRoot"/> holds no data yet: a later run must never overwrite the
    /// library with an old copy. Each folder is copied beside its place and moved in whole, the cache last, so a
    /// copy cut off part-way leaves no partial cache to be taken for the library and is made again next time.
    /// Run it only while holding the instance lock: two runs at once would copy over each other.</remarks>
    /// <param name="legacyRoot">Where the data used to live: the executable's folder.</param>
    /// <param name="dataRoot">Where it lives now.</param>
    /// <returns>Whether anything was copied.</returns>
    public static bool AdoptLegacyData(string legacyRoot, string dataRoot)
    {
        if (Path.GetFullPath(legacyRoot) == Path.GetFullPath(dataRoot)) return false;
        if (Directory.Exists(Path.Combine(dataRoot, "cache"))) return false;

        var copied = false;
        // The cache last: its presence is what says the data is here.
        foreach (var folder in new[] { "plugins", "cache" })
        {
            var from = Path.Combine(legacyRoot, folder);
            var to = Path.Combine(dataRoot, folder);
            // Already moved in by a run cut off before the cache was.
            if (!Directory.Exists(from) || Directory.Exists(to)) continue;

            var staging = Path.Combine(dataRoot, $".adopting-{folder}");
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            CopyDirectory(from, staging);
            Directory.Move(staging, to);
            copied = true;
        }
        return copied;
    }

    private static string Create(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false);
        foreach (var directory in Directory.EnumerateDirectories(from))
            CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
    }
}
