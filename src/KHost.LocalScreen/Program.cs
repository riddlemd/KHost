using System.Text.Json;
using System.Text.Json.Nodes;
using KHost.IPC.SignalR;
using KHost.LocalScreen.SystemAudio;
using Microsoft.Extensions.Logging;
using Riftway;
using Serilog;
using Serilog.Events;
using KHost.Common.Storage;

namespace KHost.LocalScreen;

internal static class Program
{
    /// <summary>The one IPC channel between the page and this process; preload.js names it too.</summary>
    private const string PageChannel = "screen";

    private static ScreenIpcController? _ipc;
    private static WindowPlacementStore? _placement;
    private static WindowChrome? _chrome;
    private static RiftwayScreenWindow? _screenWindow;

    /// <summary>A first run's window: small enough to fit any monitor rather than fill whatever it landed on.</summary>
    private static readonly WindowBounds DefaultBounds = new(80, 80, 1280, 720);
    private static readonly CancellationTokenSource _closing = new();

    private static bool _isFullScreen;
    private static int _restoreLeft, _restoreTop, _restoreWidth, _restoreHeight;

    [STAThread]
    private static int Main(string[] args)
    {
        var serverUri = GetArg(args, "--server-uri") ?? "http://localhost:5000/ipc/screen";
        var screenId = GetArg(args, "--screen-id") ?? Environment.MachineName;

        var app = RiftwayApp.Create("KHost Screen");
        var authKey = ReadAuthKey(GetArg(args, "--key-file"));

        var logLevel = ParseLogLevel(GetArg(args, "--log-level"));

        using var loggerFactory = LoggerFactory.Create(b => b
            .SetMinimumLevel(logLevel)
            .AddSerilog(CreateSerilog(screenId, logLevel), dispose: true));

        var logger = loggerFactory.CreateLogger("LocalScreen");

        var player = new StreamMediaPlayer(loggerFactory.CreateLogger<StreamMediaPlayer>());
        var systemAudio = new SystemAudioFeed(SystemAudioCaptures.ForThisComputer(), loggerFactory.CreateLogger<SystemAudioFeed>());

        _ipc = new ScreenIpcController(
            ProjectExtensions.CreateScreenClient(loggerFactory),
            player,
            loggerFactory.CreateLogger<ScreenIpcController>(),
            systemAudio);

        // The close button's own path, not app.Quit(): macOS removes the copy of the app it made at
        // launch after this, but neither after app.Quit() nor after a kill (#23). Before the window
        // exists there is nothing to close, so the app quits instead.
        _ipc.CloseRequested += (_, _) =>
        {
            if (_screenWindow is { } screen) screen.Close();
            else app.Quit();
        };

        _placement = WindowPlacementStore.ForScreen(screenId, AppPaths.DataRoot, logger);

        // Where this screen was last left; checked against the monitors once the window exists.
        var stored = _placement.Read();
        var (left, top, width, height) = stored?.Bounds ?? DefaultBounds;

        // Seeded so leaving full screen returns to the remembered window, not to 0x0.
        (_restoreLeft, _restoreTop, _restoreWidth, _restoreHeight) = (left, top, width, height);

        logger.LogInformation(
            stored is null
                ? "No stored window placement; opening at {Left},{Top} {Width}x{Height}"
                : "Restoring window placement {Left},{Top} {Width}x{Height} (full screen {FullScreen}, maximized {Maximized})",
            left, top, width, height, stored?.FullScreen ?? false, stored?.Maximized ?? false);

        // Every screen is its own process, and two on one profile would fight over Chromium's lock on it.
        var profile = ProfileDirectory(screenId);
        ScreenTemp.CreateFolder(profile);
        app.SetPath("userData", profile);
        // Songs start on a command from the host, never on a click in this window.
        app.CommandLine.AppendSwitch("autoplay-policy", "no-user-gesture-required");
        // The screen keeps no logins or secrets (a throwaway profile per run), so Chromium needs no Keychain key for
        // its cookie store. Without this, macOS asks the room for a Keychain password whenever the screen's code
        // signature changes (a release that moves it into KHost.app's own Contents/MacOS signs it as a new program).
        app.CommandLine.AppendSwitch("use-mock-keychain");

        BrowserWindow? window = null;
        var ready = false;

        void SendToPage(string json) => window!.WebContents.Send(PageChannel, JsonValue.Create(json));

        IpcMain.On(PageChannel, e =>
        {
            if (e.Args is not [{ ValueKind: JsonValueKind.String } argument]) return;
            var message = argument.GetString()!;

            // The page saying it is wired up: nothing is sent to it before this.
            if (message.Contains("\"ready\"", StringComparison.Ordinal) && !ready)
            {
                ready = true;
                var openCodecsOnly = ReadsOpenCodecsOnly(message);

                player.SendToBrowser = SendToPage;
                systemAudio.SendToPage = SendToPage;
                systemAudio.PageReset();
                _chrome!.SendToPage = SendToPage;
                _chrome.PublishState();

                _ = ConnectUntilUpAsync(
                    cancellationToken => _ipc!.ConnectAsync(serverUri, screenId, authKey, openCodecsOnly, cancellationToken),
                    () => _ipc!.LastRefusalReason, logger, serverUri, Task.Delay, _closing.Token);
                // Position keeps the host's playhead live between commands, which only report
                // on completion; the resync keeps those reports' stamps honest as clocks drift.
                _ = RepeatAsync(TimeSpan.FromSeconds(1), () => _ipc!.SendPeriodicStateAsync(), logger, _closing.Token);
                _ = RepeatAsync(TimeSpan.FromMinutes(5), () => _ipc!.ResyncClockAsync(), logger, _closing.Token);

                // Before full screen, and here rather than at construction because both need a
                // window that exists — the page being ready is the first moment that is true.
                var opening = OpenOntoMonitors(_screenWindow!, stored, logger);

                // After the fit, so un-maximizing returns to a rect that is on a monitor now.
                if (opening.Maximize)
                    _chrome!.Maximize();
                else if (stored?.Maximized == true && !opening.MovedToSecondary)
                    logger.LogInformation("Opening as a window: the monitor it was maximized on is not there now");

                if (opening.FullScreen)
                    SetFullScreen(window!, true, logger);
                else if (stored?.FullScreen == true)
                    logger.LogInformation("Opening as a window: full screen waits for a second monitor");

                return;
            }

            // Parsed once here: the player and the window each route on the same type.
            JsonDocument document;
            try { document = JsonDocument.Parse(message); }
            catch (JsonException) { return; }

            using (document)
            {
                var root = document.RootElement;

                // A second 'ready' is a fresh page, loaded again after its renderer died (the
                // screen has no Reload in its menu). It holds nothing that was drawn on it.
                if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                    && type.GetString() == "ready")
                {
                    logger.LogWarning("The screen page loaded again; asking the host to draw everything again");
                    systemAudio.PageReset();
                    _chrome!.PublishState();
                    _ = _ipc!.RedrawPageAsync();
                    return;
                }

                if (!player.HandleBrowserMessage(root, message) && !systemAudio.HandlePageMessage(root) && !_chrome!.Handle(root))
                    HandleWindowMessage(window!, root, logger);
            }
        });

        app.Ready += (_, _) =>
        {
            ScreenMenu.Apply(AppIcon.CurrentPlatform);
            var page = WritePlayerPage();

            window = new BrowserWindow(new BrowserWindowOptions
            {
                Title = "KHost Screen",
                // The page draws the window buttons, a drag strip along the top and the edges
                // (title-bar.js), the same on every OS, and hides them in full screen.
                Frame = false,
                X = left,
                Y = top,
                Width = width,
                Height = height,
                BackgroundColor = "#000000",
                Icon = AppIcon.ResolveWindowIcon(AppContext.BaseDirectory, AppIcon.CurrentPlatform),
                WebPreferences = new WebPreferences
                {
                    Preload = page.Preload,
#if !DEBUG
                    DevTools = false,
#endif
                },
            });

            // Saved as it moves, not on the way out: a screen that won't close when the host asks is
            // killed, and a crash runs no exit handler either.
            window.Moved += (_, _) => Remember();
            window.Resized += (_, _) => Remember();
            window.Maximized += (_, _) => Remember();
            window.Unmaximized += (_, _) => Remember();

            _screenWindow = new RiftwayScreenWindow(window);
            _chrome = new WindowChrome(_screenWindow, logger);

            // A renderer that dies (out of memory, a GPU fault) leaves the window blank and silent;
            // the page is loaded again, and its 'ready' has the host draw everything on it again.
            var crashReloads = new PageCrashReloads(TimeProvider.System);
            window.WebContents.RenderProcessGone += (_, e) =>
            {
                player.ForgetPageState();
                systemAudio.PageReset();

                if (crashReloads.TryTake())
                {
                    logger.LogError("The screen page's renderer ended ({Reason}, exit code {ExitCode}); loading the page again",
                        e.Reason, e.ExitCode);
                    window.WebContents.Reload();
                }
                else
                {
                    logger.LogError(
                        "The screen page's renderer ended ({Reason}, exit code {ExitCode}), more than {Max} times in a minute; " +
                        "leaving it closed. Reopen the screen from the host",
                        e.Reason, e.ExitCode, PageCrashReloads.MaxPerMinute);
                }
            };
            window.WebContents.Unresponsive += (_, _) => logger.LogWarning("The screen page has stopped answering");
            window.WebContents.Responsive += (_, _) => logger.LogInformation("The screen page is answering again");

            MacDockIcon.TrySet(logger);

            // A file rather than a string: a file page is a secure context, which secure-context
            // gated APIs need. The file is the same page, written once per run.
            window.LoadUrl(new Uri(page.Page).AbsoluteUri);

            logger.LogInformation("LocalScreen starting: server={ServerUri} screen={ScreenId}", serverUri, screenId);
        };

        // Returns once the window has closed: the last window closing quits the app.
        var exitCode = app.Run();

        // Stops the connect retry loop, which otherwise keeps a closing screen alive waiting on
        // its next delay.
        _closing.Cancel();

        if (_pagePath is { } pageDirectory)
        {
            try { Directory.Delete(pageDirectory, recursive: true); }
            catch (Exception ex) { logger.LogDebug(ex, "Could not remove the page at '{Path}'", pageDirectory); }
        }

        _placement.Dispose();
        _ipc.DisposeAsync().AsTask().GetAwaiter().GetResult();
        systemAudio.Dispose();
        Log.CloseAndFlush();
        _closing.Dispose();

        return exitCode;
    }

    /// <summary>Chromium's profile for one screen, outside the binary's folder: a signed bundle is read-only.</summary>
    internal static string ProfileDirectory(string screenId)
    {
        var safe = string.Concat(screenId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return Path.Combine(ScreenTemp.Current, "profiles", safe);
    }

    /// <summary>Moves a remembered window onto the monitors there are now and says how it opens; see
    /// <see cref="MonitorSpace.Open"/>.</summary>
    private static ScreenOpening OpenOntoMonitors(RiftwayScreenWindow window, WindowPlacement? stored, Microsoft.Extensions.Logging.ILogger logger)
    {
        WindowBounds current = default;
        try
        {
            current = window.Bounds;
            var opening = MonitorSpace.Open(current, stored, window.Monitors, DefaultBounds);

            if (opening.Fitted != current)
                logger.LogWarning("The stored placement {Stored} does not fit the monitors there are now; opening at {Fitted}",
                    current, opening.Fitted);

            if (opening.MovedToSecondary)
                logger.LogInformation("Opening on the second monitor at {Placed} rather than the primary at {Fitted}",
                    opening.Placed, opening.Fitted);

            if (opening.Placed != current) window.SetBounds(opening.Placed);

            return opening;
        }
        catch (Exception ex)
        {
            // Never worth failing a screen over: a window in an odd place still shows the song. Unreadable monitors
            // count as one: a window is the safe way to open.
            logger.LogWarning(ex, "Could not check the window is on a monitor");
            return new ScreenOpening(current, current, Maximize: stored?.Maximized == true, FullScreen: false);
        }
    }

    /// <summary>The page's 'ready' message saying its engine decodes no H.264 or AAC.</summary>
    /// <remarks>False when the message cannot be read or does not say: every engine before Riftway
    /// decoded H.264, so that is what a silent page gets.</remarks>
    internal static bool ReadsOpenCodecsOnly(string message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("openCodecsOnly", out var value)
                && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Where the page was written, so it can be cleaned up when the screen closes.</summary>
    private static string? _pagePath;

    /// <summary>Writes the built page and its preload beside the screen's own temp state and answers their paths.</summary>
    internal static (string Page, string Preload) WritePlayerPage()
    {
        var root = ScreenTemp.Current;
        var directory = Path.Combine(root, Environment.ProcessId.ToString());

        SweepAbandonedPages(root);
        ScreenTemp.CreateFolder(directory);

        var path = Path.Combine(directory, "player.html");
        File.WriteAllText(path, ScreenPage.Build(ScreenPageOptions.Screen));

        var preload = Path.Combine(directory, "preload.js");
        File.WriteAllText(preload, ScreenPage.ReadResource("screen-ui/preload.js"));

        _pagePath = directory;
        return (path, preload);
    }

    /// <summary>Removes pages left by screens that are no longer running.</summary>
    private static void SweepAbandonedPages(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;

            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
                if (pid == Environment.ProcessId) continue;

                try { _ = System.Diagnostics.Process.GetProcessById(pid); continue; }
                catch (ArgumentException) { }

                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }
        catch { }
    }

    /// <summary>Full screen and maximized are remembered as flags over the windowed rect; see <see cref="WindowPlacement"/>.</summary>
    private static void Remember()
    {
        if (_placement is null || _screenWindow is null) return;

        try
        {
            var placement = WindowPlacement.Capture(
                _screenWindow.Bounds,
                _screenWindow.IsMinimized,
                _chrome?.IsMaximized ?? false,
                _chrome?.RestoreBounds ?? default,
                _isFullScreen,
                new WindowBounds(_restoreLeft, _restoreTop, _restoreWidth, _restoreHeight));

            if (placement is not null) _placement.Schedule(placement);
        }
        catch
        {
            // Reading the window can throw while it is being torn down; a lost position is nothing.
        }
    }

    /// <summary>Handles the page messages that drive the window rather than the player.</summary>
    private static void HandleWindowMessage(BrowserWindow window, JsonElement root, Microsoft.Extensions.Logging.ILogger logger)
    {
        var type = root.TryGetProperty("type", out var p) ? p.GetString() : null;

        switch (type)
        {
            case "toggle-fullscreen":
                SetFullScreen(window, !_isFullScreen, logger);
                break;
            case "exit-fullscreen":
                if (_isFullScreen) SetFullScreen(window, false, logger);
                break;
        }
    }

    /// <summary>Fills the monitor the window is on with the picture alone.</summary>
    /// <remarks>On macOS the simple full screen: native full screen moves the window to a Space of
    /// its own and blanks every other display, so the host loses the console it runs the show from.
    /// </remarks>
    private static void SetFullScreen(BrowserWindow window, bool fullScreen, Microsoft.Extensions.Logging.ILogger logger)
    {
        try
        {
            if (fullScreen)
                (_restoreLeft, _restoreTop, _restoreWidth, _restoreHeight) = _screenWindow!.Bounds;

            if (OperatingSystem.IsMacOS()) window.SetSimpleFullScreen(fullScreen);
            else window.SetFullScreen(fullScreen);

            _isFullScreen = fullScreen;
            _chrome?.FullScreen = fullScreen;
            logger.LogInformation("Full screen {FullScreen}; window now {Bounds}", fullScreen, _screenWindow!.Bounds);
            Remember();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not change the window to full screen {FullScreen}", fullScreen);
        }
    }

    /// <summary>How long to wait before each retry of the first connection, then this far apart.</summary>
    private static readonly TimeSpan[] ConnectBackoff =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)];

    private static readonly TimeSpan ConnectRetryInterval = TimeSpan.FromSeconds(15);

    /// <summary>Keeps trying until the host answers or the window closes.</summary>
    /// <remarks>Only the first connection: once one is up, the client wins back a closed link
    /// itself, so returning here leaves one reconnect path rather than two.</remarks>
    internal static async Task ConnectUntilUpAsync(
        Func<CancellationToken, Task> connectAsync,
        Func<string?> lastRefusalReason,
        Microsoft.Extensions.Logging.ILogger logger,
        string serverUri,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; !cancellationToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await connectAsync(cancellationToken);
                logger.LogInformation("Connected to IPC server");
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                var wait = attempt < ConnectBackoff.Length ? ConnectBackoff[attempt] : ConnectRetryInterval;

                // A refusal reached the host and was told no — not a network problem, and the
                // stack trace below is one that never gets fixed by retrying.
                if (lastRefusalReason() is { } reason)
                {
                    if (attempt == 0)
                        logger.LogWarning("Registration refused by the host: {Reason}", reason);
                    else
                        logger.LogDebug("Still refused by the host: {Reason}", reason);
                }
                // The first failure is the one worth a stack trace: a host that is simply not up
                // yet would otherwise fill the night's log with the same exception.
                else if (attempt == 0)
                    logger.LogWarning(ex, "Could not reach the IPC server at {Uri}; retrying", serverUri);
                else
                    logger.LogDebug("Still could not reach {Uri} (attempt {Attempt}): {Message}", serverUri, attempt + 1, ex.Message);

                try
                {
                    await delayAsync(wait, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>The host writes this file, its path handed in; absence means unprovisioned.</summary>
    private static byte[] ReadAuthKey(string? keyFilePath)
    {
        if (string.IsNullOrWhiteSpace(keyFilePath))
            throw new InvalidOperationException("No --key-file was given; the host provisions one for every screen it launches.");

        return Convert.FromBase64String(File.ReadAllText(keyFilePath).Trim());
    }

    /// <summary>Runs <paramref name="action"/> every <paramref name="interval"/> until canceled.</summary>
    /// <remarks>A throw is logged and the next tick runs anyway: one failed send must not end
    /// position reports for the rest of the night.</remarks>
    internal static async Task RepeatAsync(
        TimeSpan interval, Func<Task> action, Microsoft.Extensions.Logging.ILogger logger, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                try
                {
                    await action();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "A repeating screen task failed; it runs again next tick");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Anchored to the executable, not the working directory.</summary>
    /// <remarks>A launched screen inherits the host's working directory; the log would land unseen.</remarks>
    private static Serilog.Core.Logger CreateSerilog(string screenId, LogLevel minimum)
    {
        var logDirectory = AppPaths.Logs;
        Directory.CreateDirectory(logDirectory);
        Telemetry.KHostLogFiles.SweepStaleLogs(logDirectory);

        return new LoggerConfiguration()
            .MinimumLevel.Is(ToSerilog(minimum))
            .WriteTo.Console()
            .WriteTo.File(
                // Own file per launch (pid breaks a same-second tie), so a relaunch never shares —
                // and never fights over — the file a still-closing previous run was writing.
                path: Path.Combine(logDirectory, Telemetry.KHostLogFiles.ScreenFileName(screenId, Environment.ProcessId)),
                rollingInterval: RollingInterval.Infinite,
                rollOnFileSizeLimit: true,
                fileSizeLimitBytes: 10_000_000,
                retainedFileCountLimit: null,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    /// <summary>Debug carries the raw per-tick state a page reports, the only view of a playhead.</summary>
    private static LogLevel ParseLogLevel(string? value)
        => Enum.TryParse<LogLevel>(value, ignoreCase: true, out var level) ? level : LogLevel.Information;

    private static LogEventLevel ToSerilog(LogLevel level) => level switch
    {
        LogLevel.Trace => LogEventLevel.Verbose,
        LogLevel.Debug => LogEventLevel.Debug,
        LogLevel.Warning => LogEventLevel.Warning,
        LogLevel.Error => LogEventLevel.Error,
        LogLevel.Critical => LogEventLevel.Fatal,
        _ => LogEventLevel.Information,
    };

    private static string? GetArg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

}
