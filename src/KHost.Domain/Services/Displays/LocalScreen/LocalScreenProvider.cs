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

        /// <summary>Whether the screen's idle visualization (and the "Up next" card's) may listen to this
        /// computer's own sound, so break music another app plays moves it. On unless turned off; only a
        /// Windows screen can, and the setting is read live.</summary>
        public bool FollowComputerSound { get; set; } = true;
    }

    private const int ExitGraceMilliseconds = 2000;

    private readonly ServiceOptions _options;
    private readonly IScreenKeyStore _keyStore;
    private readonly ILogger<LocalScreenProvider> _logger;
    private readonly ConcurrentDictionary<string, Process> _processes = new();

    private readonly IScreenServer? _screens;

    public LocalScreenProvider(IOptions<ServiceOptions> options, IScreenKeyStore keyStore, ILogger<LocalScreenProvider> logger,
        IScreenServer? screens = null)
    {
        _options = options.Value;
        _keyStore = keyStore;
        _logger = logger;
        _screens = screens;
    }

    /// <summary>The longest the host waits for its "close your window" to go out.</summary>
    internal TimeSpan AskTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long screens that were asked get to close their windows, all at once, before the
    /// rest are killed.</summary>
    internal TimeSpan QuitGrace { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Ends a screen that would not close; a test watches it.</summary>
    internal Action<Process> Kill { get; init; } = process => process.Kill(entireProcessTree: true);

    public string Name => "Local";

    public bool IsAvailable => File.Exists(ResolvedExePath);

    public async Task LaunchAsync(string screenId, CancellationToken cancellationToken = default)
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
            Close([(screenId, earlier)], []);

        _logger.LogInformation("Launching local screen '{ScreenId}' via {ExePath}", screenId, exePath);

        // A fresh key per launch, handed over by file path rather than value: the value on the
        // command line would show up in the process list to every local user.
        var keyFile = await _keyStore.ProvisionAsync(screenId, cancellationToken);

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
    }

    /// <summary>Closes the screens this provider started: asked by name to close their windows, then
    /// killed if still running. A screen an earlier KHost started that registered here is asked too.</summary>
    /// <remarks>Asked by name, never by a broadcast, which would also reach screens running on other
    /// machines.</remarks>
    public void CloseSpawnedScreens()
    {
        // Take each screen out of the map as it is handled, so running this on the way down and
        // again on disposal does the work once.
        var screens = new List<(string ScreenId, Process Process)>();
        foreach (var screenId in _processes.Keys)
        {
            if (_processes.TryRemove(screenId, out var process))
                screens.Add((screenId, process));
        }

        Close(screens, AdoptedScreens([.. screens.Select(s => s.ScreenId)]));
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

    /// <summary>Closes screens already taken out of the map, and revokes their keys.</summary>
    /// <remarks>Each is first asked to close its window, which ends it as its close button would: macOS
    /// removes the copy of the app it made at launch only after a normal exit, so a killed screen left
    /// about 300 MB behind every time (#23). Nothing here may hold the host up (it runs as KHost quits,
    /// and on a relaunch): the asks get <see cref="AskTimeout"/>, the screens that were asked share one
    /// <see cref="QuitGrace"/>, and whatever is still running then is killed as before.</remarks>
    private void Close(IReadOnlyList<(string ScreenId, Process Process)> screens, IReadOnlyList<string> adopted)
    {
        try
        {
            var running = screens.Where(s => !HasExited(s.Process)).ToList();
            foreach (var (screenId, _) in running)
                _logger.LogInformation("Closing local screen '{ScreenId}'", screenId);
            foreach (var screenId in adopted)
                _logger.LogInformation("Closing local screen '{ScreenId}', started by an earlier KHost", screenId);

            // One ask for both, so the adopted add nothing to the time the host is held.
            var asked = AskToClose([.. running.Select(s => s.ScreenId), .. adopted]);

            var grace = Stopwatch.StartNew();
            foreach (var (_, process) in running.Where(s => asked.Contains(s.ScreenId)))
            {
                var left = QuitGrace - grace.Elapsed;
                if (left <= TimeSpan.Zero) break;
                WaitForExit(process, left);
            }

            foreach (var (screenId, process) in running)
            {
                if (HasExited(process)) continue;

                if (asked.Contains(screenId))
                    _logger.LogWarning("Local screen '{ScreenId}' did not close when asked; killing it", screenId);

                KillAndWait(screenId, process);
            }
        }
        finally
        {
            // The key dies with the screen it was for: a relaunch mints a fresh one, and a lingering
            // file is one more thing that could authenticate something we are no longer running.
            foreach (var (screenId, process) in screens)
            {
                _keyStore.Revoke(screenId);
                process.Dispose();
            }

            // With no process to kill, a revoked key is what keeps one that ignored the ask from
            // registering again.
            foreach (var screenId in adopted)
                _keyStore.Revoke(screenId);
        }
    }

    /// <summary>Screens registered here that this provider did not start: left by a KHost that went
    /// without closing them (a crash, a force quit), they kept their key and reconnected.</summary>
    /// <remarks>Waits at most <see cref="AskTimeout"/>; a server that cannot say gives none.</remarks>
    private IReadOnlyList<string> AdoptedScreens(IReadOnlyCollection<string> started)
    {
        if (_screens is not { } server)
            return [];

        try
        {
            var read = Task.Run(async () =>
            {
                var ids = new List<string>();
                if (server.GetConnectedScreensAsync() is { } connected)
                    await foreach (var connection in connected)
                        ids.Add(connection.ScreenId);
                return ids;
            });
            if (!read.Wait(AskTimeout))
                return [];
            return [.. read.Result.Where(id => !started.Contains(id)).Distinct()];
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not list the connected local screens");
            return [];
        }
    }

    /// <summary>Sends "close your window" to each screen, waiting at most <see cref="AskTimeout"/>.</summary>
    /// <returns>The screens the ask reached. One not connected (still starting, link down) or whose send
    /// failed or ran out of time is not waited on.</returns>
    private HashSet<string> AskToClose(IReadOnlyList<string> screenIds)
    {
        var asked = new HashSet<string>();
        if (_screens is not { } server || screenIds.Count == 0)
            return asked;

        // Task.Run: a send that blocks before its first await must not hold this thread either.
        var sends = screenIds.ToDictionary(id => id, id => Task.Run(() => server.SendCommandAsync(id, new CloseWindowCommand())));

        try { Task.WaitAll([.. sends.Values], AskTimeout); }
        catch (Exception ex) { _logger.LogDebug(ex, "Could not ask every local screen to close"); }

        foreach (var (screenId, send) in sends)
        {
            if (send.IsCompletedSuccessfully && send.Result)
            {
                asked.Add(screenId);
                _logger.LogInformation("Asked local screen '{ScreenId}' to close its window", screenId);
            }
            else if (send.IsCompletedSuccessfully)
                _logger.LogInformation("Local screen '{ScreenId}' is not connected to ask; closing it outright", screenId);
            else
                _logger.LogWarning(send.Exception, "Could not ask local screen '{ScreenId}' to close ({Outcome}); closing it outright",
                    screenId, send.IsCompleted ? "failed" : "no answer in time");
        }

        return asked;
    }

    private void KillAndWait(string screenId, Process process)
    {
        try
        {
            Kill(process);
            process.WaitForExit(ExitGraceMilliseconds);
        }
        catch (Exception ex)
        {
            // A screen that will not die must not hold the host's shutdown open.
            _logger.LogWarning(ex, "Could not close local screen '{ScreenId}'", screenId);
        }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    private static void WaitForExit(Process process, TimeSpan timeout)
    {
        try { process.WaitForExit(timeout); }
        catch (InvalidOperationException) { }
    }

    private string ResolvedExePath =>
        ResolveExePath(_options.ExePath, AppContext.BaseDirectory, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
}
