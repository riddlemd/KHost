using KHost.Abstractions.Services;
using KHost.Common.Storage;
using KHost.Domain.Services;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Riftway;
using Riftway.Blazor;
using Serilog;

namespace KHost.UserInterface.Startup;

/// <summary>The console window: the UI's components rendered in-process into a Riftway window (Blazor Hybrid).</summary>
/// <remarks>Kestrel keeps serving beside it, for screens, network clients and the media the page loads.</remarks>
internal static class NativeShell
{
    /// <summary>Starts the host, opens the window on this thread, and stops the host once the window has closed.</summary>
    internal static int RunWithNativeShell(this WebApplication app, RiftwayApp shell)
    {
        app.StartAsync().GetAwaiter().GetResult();

        var baseUri = HostLifetime.ResolveBaseAddress(app);
        if (baseUri is null)
        {
            Log.Fatal("Could not resolve a listening address for the window's media");
            Log.CloseAndFlush();
            app.StopAsync().GetAwaiter().GetResult();
            return 1;
        }

        // The page's own media and theme requests, on the app:// origin, go on to the host here.
        using var host = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(baseUri + "/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var lockDown = !Program.IsDebugBuild;
        var startPath = StartPathAsync(app).GetAwaiter().GetResult();

        BrowserWindow? window = null;
        // Set while Chromium reports the page hung; a crash is read from the page itself.
        var pageHung = false;
        var placements = WindowPlacementStore.ForConsole(AppPaths.DataRoot, app.Logger);
        var closeGuard = new ConsoleCloseGuard(
            app.Services.GetRequiredService<IDialogService>(),
            app.Services.GetRequiredService<ISingerQueueService>(),
            app.Services.GetRequiredService<IPerformanceService>(),
            app.Services.GetRequiredService<ICloseIntent>(),
            () => AskNativelyAsync(window),
            () => window is { } w && !pageHung && !w.WebContents.IsCrashed(),
            app.Logger);
        shell.Ready += (_, _) =>
        {
            AppMenu.Apply(AppIcon.CurrentPlatform);
            MacDockIcon.TrySet(app.Logger);

            var opening = OpeningPlacement(placements.Read(), app.Logger);

            window = new BrowserWindow(WindowOptions(
                opening, AppIcon.ResolveWindowIcon(AppContext.BaseDirectory, AppIcon.CurrentPlatform), lockDown));

            window.PageTitleUpdated += KeepAppTitle;
            // The ✕, Cmd+Q and the Exit menu all land here: held until the host answers "Close KHost?".
            var opened = window;
            window.Closing += (_, e) => e.Cancel = !closeGuard.OnClosing(opened.Close);
            window.WebContents.Unresponsive += (_, _) => pageHung = true;
            window.WebContents.Responsive += (_, _) => pageHung = false;
            RememberPlacement(window, placements, opening?.Bounds);
            if (opening?.Maximize == true)
            {
                // Created hidden (WindowOptions), so the host never sees it windowed first. Windows and
                // Linux show a hidden window when maximizing it; macOS leaves it hidden, so show it then.
                window.Maximize();
                if (!window.IsVisible) window.Show();
            }

            // A link to the outside opens the browser, never a second app window.
            var links = app.Services.GetRequiredService<IExternalLinkService>();
            window.WebContents.SetWindowOpenHandler(details => OpenInBrowser(details, links, app.Logger));

            window.LoadBlazor<Routes>(app.Services, options: new BlazorWebViewOptions
            {
                HostPage = "native.html",
                StartPath = startPath,
                RootComponents = [new BlazorRootComponent(typeof(HeadOutlet), "head::after")],
                RequestHandler = (request, ct) => NativeShellRequests.HandleAsync(request, host, lockDown, ct),
            });

            Log.Information("Opened the console window at {StartPath}; media from {BaseUri}", startPath, baseUri);
        };

        // The host can stop on its own (a restart after an update); the window goes with it.
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            // A stop the host started itself asks nobody, and keeps the queue.
            closeGuard.Approve();

            // Closing the window stops Chromium first and the host after; then there is nothing left to quit.
            try { shell.Quit(); }
            catch (InvalidOperationException) { }
        });

        // Returns once the last window has closed.
        var exitCode = shell.Run();

        // Before the log closes below: the last write's warning, if it fails, must still reach the log file.
        placements.Dispose();

        // Unconditional: stopping an already-stopped host is a no-op.
        app.StopAsync().GetAwaiter().GetResult();
        Log.CloseAndFlush();
        return exitCode;
    }

    /// <summary>"Close KHost?" in the system's own box, for when the console page cannot ask.</summary>
    /// <remarks>The same three answers as the console's dialog; Cancel, Esc and the box's own close
    /// keep KHost open.</remarks>
    private static async Task<CloseChoice> AskNativelyAsync(BrowserWindow? window)
    {
        var result = await Dialog.ShowMessageBoxAsync(window, new MessageBoxOptions
        {
            Type = MessageBoxType.Warning,
            Title = "KHost",
            Message = "Close KHost?",
            Detail = "Close clears the singers and their queued songs. Restart doesn't clear singers: "
                     + "KHost opens again with everyone still in the queue.",
            Buttons = ["Cancel", "Restart", "Close"],
            DefaultId = 0,
            CancelId = 0,
            NoLink = true,
        });

        return result.Response switch
        {
            1 => CloseChoice.Restart,
            2 => CloseChoice.Close,
            _ => CloseChoice.None,
        };
    }

    /// <summary>The console window's options. A window that will open maximized is created hidden:
    /// Riftway shows a window as it is created, and maximizing one already on screen drew it at its
    /// windowed size first, then jumped (issue 31).</summary>
    internal static BrowserWindowOptions WindowOptions(ConsoleWindowOpening? opening, string? icon, bool lockDown) => new()
    {
        Title = "KHost",
        X = opening?.Bounds.Left,
        Y = opening?.Bounds.Top,
        Width = opening?.Bounds.Width ?? ConsoleWindowFit.DefaultWidth,
        Height = opening?.Bounds.Height ?? ConsoleWindowFit.DefaultHeight,
        // Without a known monitor there is no work area to center on; the OS picks.
        Center = opening is null,
        Show = opening?.Maximize != true,
        Icon = icon,
        BackgroundColor = "#140a24",
        // Release closes the inspector and its shortcuts; the page's own lockdown is shell.js.
        WebPreferences = new WebPreferences { DevTools = !lockDown },
    };

    /// <summary>Where the window opens on the monitors there are now; null when they cannot be read.</summary>
    private static ConsoleWindowOpening? OpeningPlacement(WindowPlacement? stored, Microsoft.Extensions.Logging.ILogger logger)
    {
        try
        {
            // Riftway reports displays in the same DIPs a window is sized in; MonitorSpace.Primary finds the primary
            // at the origin, wherever it is listed.
            List<ScreenMonitor> monitors = [.. Screen.GetAllDisplays().Select(d => new ScreenMonitor(ToBounds(d.Bounds), ToBounds(d.WorkArea)))];

            return monitors.Count == 0 ? null : ConsoleWindowFit.Open(stored, monitors);
        }
        catch (Exception ex)
        {
            // Never worth failing the console over: a window the OS placed still works.
            logger.LogWarning(ex, "Could not read the monitors to fit the console window to");
            return null;
        }
    }

    /// <summary>Stores the window's windowed rect and whether it is maximized whenever either changes, and at close.</summary>
    /// <param name="opening">Where the window was made, which is the rect un-maximizing returns to until it is moved.</param>
    private static void RememberPlacement(BrowserWindow window, WindowPlacementStore placements, WindowBounds? opening)
    {
        var normal = new NormalBoundsMemory(opening ?? ToBounds(window.GetBounds()), TimeProvider.System);

        void Remember(object? sender, EventArgs e)
        {
            var minimized = window.IsMinimized;
            var fullScreen = window.IsFullScreen;
            var maximized = window.IsMaximized;

            // Only Windows keeps the restored rect itself; elsewhere Riftway's copy can hold the maximized frame.
            WindowBounds? trusted = maximized && OperatingSystem.IsWindows() ? ToBounds(window.GetNormalBounds()) : null;

            if (CapturePlacement(ToBounds(window.GetBounds()), minimized, maximized, fullScreen, trusted, normal) is { } placement)
                placements.Schedule(placement);
        }

        window.Moved += Remember;
        window.Resized += Remember;
        window.Maximized += Remember;
        window.Unmaximized += Remember;
        window.Closing += (sender, e) => Remember(sender, e);
    }

    /// <summary>What the console remembers of its window as it is now; null while minimized or full screen.</summary>
    /// <param name="trustedNormal">The restored rect as the window system keeps it, where it can be relied on.</param>
    /// <param name="normal">The windowed rects seen so far: fed while the window is windowed, asked while it is
    /// maximized, so a maximized rect never stands in for the one un-maximizing returns to.</param>
    internal static WindowPlacement? CapturePlacement(
        WindowBounds current, bool minimized, bool maximized, bool fullScreen, WindowBounds? trustedNormal, NormalBoundsMemory normal)
    {
        var windowed = !minimized && !maximized && !fullScreen;
        if (windowed) normal.Windowed(current);

        var restore = maximized && !minimized && !fullScreen ? normal.ForMaximized(trustedNormal) : current;

        // The console does not remember full screen: nothing is recorded while it is.
        return WindowPlacement.Capture(current, minimized, maximized, restore, fullScreen, fullScreenRestore: null);
    }

    private static WindowBounds ToBounds(Rectangle r) => new(r.X, r.Y, r.Width, r.Height);

    /// <summary>A page's request for a new window: a web link opens in the OS's browser, anything else is refused,
    /// and the window itself never opens.</summary>
    /// <remarks>Checked here rather than in <see cref="IExternalLinkService"/>, which also opens folders on purpose:
    /// the OS shell runs whatever it is handed, and a page link (a lyrics plugin's, say) may name a file or a
    /// program's scheme.</remarks>
    internal static WindowOpenHandlerResponse OpenInBrowser(WindowOpenDetails details, IExternalLinkService links, Microsoft.Extensions.Logging.ILogger logger)
    {
        if (Uri.TryCreate(details.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            links.Open(uri.AbsoluteUri);
        else
            logger.LogWarning("Refused to open {Url} from the console: only web links open in the browser", details.Url);

        return WindowOpenHandlerResponse.Deny;
    }

    /// <summary>Keeps the window titled "KHost".</summary>
    /// <remarks>Each page titles itself ("KHost: Hosting Dashboard") and Riftway, as Electron, would put that on the
    /// title bar and taskbar.</remarks>
    internal static void KeepAppTitle(object? sender, PageTitleUpdatedEventArgs e) => e.Cancel = true;

    /// <summary>Where the window opens: what a browser tab's first request would be redirected to (the setup wizard
    /// on a new install, or a <c>--start-page</c>), else the console.</summary>
    internal static async Task<string> StartPathAsync(WebApplication app)
    {
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.Path = "/";
        foreach (var provider in app.Services.GetServices<IStartupRedirectProvider>())
        {
            if (await provider.ShouldRedirectAsync(context)) return await provider.GetRedirectPathAsync();
        }
        return "/";
    }
}
