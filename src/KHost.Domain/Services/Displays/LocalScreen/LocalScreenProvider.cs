using System.Collections.Concurrent;
using System.Diagnostics;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services.Displays.LocalScreen;

public sealed class LocalScreenProvider : IScreenProvider, IDisposable
{
    public sealed class ServiceOptions
    {
        public const string SectionName = "LocalScreen";
        public string? ExePath { get; set; }
        public string ServerUri { get; set; } = "http://localhost:5000/ipc/screen";

        /// <summary>The screen's minimum log level, a Microsoft.Extensions.Logging name; the
        /// host fills it with its own when unset.</summary>
        public string? LogLevel { get; set; }
    }

    private const int ExitGraceMilliseconds = 2000;

    private readonly ServiceOptions _options;
    private readonly IScreenKeyStore _keyStore;
    private readonly ILogger<LocalScreenProvider> _logger;
    private readonly ConcurrentDictionary<string, Process> _processes = new();

    public LocalScreenProvider(IOptions<ServiceOptions> options, IScreenKeyStore keyStore, ILogger<LocalScreenProvider> logger)
    {
        _options = options.Value;
        _keyStore = keyStore;
        _logger = logger;
    }

    public string Name => "Local";

    public bool IsAvailable => File.Exists(ResolvedExePath);

    public Task LaunchAsync(string screenId, CancellationToken cancellationToken = default)
    {
        var exePath = ResolvedExePath;

        // Process.Start would otherwise surface a bare Win32Exception that names nothing.
        if (!File.Exists(exePath))
            throw new FileNotFoundException($"Screen executable not found at '{exePath}'.", exePath);

        // One process per screen. A launch while an earlier one is still starting (a second press,
        // a retry after the registration timed out) closes the earlier one first: left running, it
        // would hold the key this launch overwrites, retry a refused registration all night, and be
        // out of reach of CloseSpawnedScreens.
        if (_processes.TryRemove(screenId, out var earlier))
            Close(screenId, earlier);

        _logger.LogInformation("Launching local screen '{ScreenId}' via {ExePath}", screenId, exePath);

        // A fresh key per launch, handed over by file path rather than value: the value on the
        // command line would show up in the process list to every local user.
        var keyFile = _keyStore.Provision(screenId);

        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
        };

        foreach (var argument in BuildArguments(_options.ServerUri, screenId, keyFile, _options.LogLevel))
            psi.ArgumentList.Add(argument);

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start process: {exePath}");

        _processes[screenId] = process;

        process.Exited += (_, _) => OnExited(screenId, process);
        process.EnableRaisingEvents = true;

        return Task.CompletedTask;
    }

    /// <summary>Kills the processes this provider started, not by asking them to quit over IPC.</summary>
    /// <remarks>A hub message would also reach screens running on other machines.</remarks>
    public void CloseSpawnedScreens()
    {
        // Take each screen out of the map as it is handled, so running this on the way down and
        // again on disposal does the work once.
        foreach (var screenId in _processes.Keys)
        {
            if (_processes.TryRemove(screenId, out var process))
                Close(screenId, process);
        }
    }

    public void Dispose() => CloseSpawnedScreens();

    /// <summary>Tracks an already-started process as if this provider had launched it.</summary>
    internal void Track(string screenId, Process process) => _processes[screenId] = process;

    internal bool IsTracking(string screenId) => _processes.ContainsKey(screenId);

    internal int? TrackedProcessId(string screenId) => _processes.TryGetValue(screenId, out var process) ? process.Id : null;

    // The apphost is only .exe on Windows, so a hardcoded name makes IsAvailable false elsewhere. On
    // macOS the screen must run from inside a bundle (Chromium will not start from a bare executable):
    // its own nested KHost.LocalScreen.app in a dev build, or KHost.app itself in a release, whose
    // Contents/MacOS holds the screen's apphost beside KHost's so both share one Chromium and .NET.
    // Path.Combine leaves a rooted second argument alone, so an absolute configured path still wins.
    // A Windows publish replaces the apphost with Riftway's sandboxed KHost.Screen.exe; a dev build has only the apphost.
    internal static string ResolveExePath(string? configuredExePath, string baseDirectory, bool isWindows, bool isMacOS = false,
        Func<string, bool>? fileExists = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredExePath))
            return Path.Combine(baseDirectory, configuredExePath);
        var exists = fileExists ?? File.Exists;
        if (isWindows)
            return Path.Combine(baseDirectory, exists(Path.Combine(baseDirectory, PublishedWindowsExe)) ? PublishedWindowsExe : "KHost.LocalScreen.exe");
        var nested = Path.Combine(baseDirectory, "KHost.LocalScreen.app", "Contents", "MacOS", "KHost.LocalScreen");
        return isMacOS && exists(nested) ? nested : Path.Combine(baseDirectory, "KHost.LocalScreen");
    }

    internal const string PublishedWindowsExe = "KHost.Screen.exe";

    // Must stay one element per argument: screen ids are generated as "Screen 1", and a single
    // concatenated argument string would split that in two, leaving every screen named "Screen".
    internal static string[] BuildArguments(string serverUri, string screenId, string keyFile, string? logLevel = null)
        => string.IsNullOrWhiteSpace(logLevel)
            ? ["--server-uri", serverUri, "--screen-id", screenId, "--key-file", keyFile]
            : ["--server-uri", serverUri, "--screen-id", screenId, "--key-file", keyFile, "--log-level", logLevel];

    /// <summary>A screen that went on its own (its close button, a crash) is cleaned up as one the
    /// host closed: its key revoked, its handle released.</summary>
    private void OnExited(string screenId, Process process)
    {
        // Only while this process is still the one tracked: a screen closed for a relaunch exits
        // after its successor took the id, and acting by id alone would untrack the live one and
        // revoke its key. One closed by the host is already out of the map and handled there.
        if (!_processes.TryRemove(new KeyValuePair<string, Process>(screenId, process)))
            return;

        _logger.LogInformation("Local screen '{ScreenId}' exited", screenId);
        _keyStore.Revoke(screenId);
        process.Dispose();
    }

    /// <summary>Kills a screen already taken out of the map, and revokes its key.</summary>
    private void Close(string screenId, Process process)
    {
        // The key dies with the screen it was for: a relaunch mints a fresh one, and a lingering
        // file is one more thing that could authenticate something we are no longer running.
        _keyStore.Revoke(screenId);

        try
        {
            if (!process.HasExited)
            {
                _logger.LogInformation("Closing local screen '{ScreenId}'", screenId);
                process.Kill(entireProcessTree: true);
                process.WaitForExit(ExitGraceMilliseconds);
            }
        }
        catch (Exception ex)
        {
            // A screen that will not die must not hold the host's shutdown open.
            _logger.LogWarning(ex, "Could not close local screen '{ScreenId}'", screenId);
        }
        finally
        {
            process.Dispose();
        }
    }

    private string ResolvedExePath =>
        ResolveExePath(_options.ExePath, AppContext.BaseDirectory, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
}
