using System.Text.Json.Nodes;
using Velopack;
using Velopack.Sources;

namespace KHost.UserInterface.Services;

/// <summary>Checks the update feed once, as KHost starts, and never again that run.</summary>
/// <remarks>
/// <para>Only in the window, and only for a Velopack install with a feed configured: a dev run, a loose publish and
/// <c>--headless</c> never check.</para>
/// <para>With automatic updates on (App Settings → Updates, the default) a newer release is downloaded in the
/// background and installed by Velopack as KHost next starts (<see cref="AutomaticAtStartup"/>), so nothing ever
/// restarts or asks to mid-show. With them off it is only announced (<see cref="AvailableVersion"/>): nothing is
/// downloaded, and an update already downloaded waits.</para>
/// </remarks>
public sealed class AppUpdateService(IConfiguration configuration, ILogger<AppUpdateService> logger) : BackgroundService
{
    /// <summary>The configuration section the update settings sit in.</summary>
    public const string SectionName = "Updates";

    /// <summary>The feed: a folder, an http(s) URL or a GitHub repository URL. Empty turns update checks off.</summary>
    public const string FeedUrlKey = SectionName + ":FeedUrl";

    /// <summary>The App Setting's key within <see cref="SectionName"/>: download and install updates by themselves.</summary>
    public const string AutomaticName = "Automatic";

    /// <summary>The App Setting: download and install updates by themselves. On when unset.</summary>
    public const string AutomaticKey = SectionName + ":" + AutomaticName;

    /// <summary>The App Setting's key within <see cref="SectionName"/>: which releases this copy updates to.</summary>
    public const string ChannelName = "Channel";

    /// <summary>The App Setting: which releases this copy updates to (<see cref="UpdateChannel"/>). Stable when unset.</summary>
    public const string ChannelKey = SectionName + ":" + ChannelName;

    /// <summary>What a check asks the feed for, read from the settings at each check.</summary>
    internal readonly record struct UpdatePlan(bool IncludeTestBuilds);

    /// <summary>The settings a check follows.</summary>
    internal static UpdatePlan ReadPlan(IConfiguration configuration)
        => new(IncludeTestBuilds: ChannelOf(configuration) == UpdateChannel.Test);

    // Anything the dropdown doesn't offer (a hand edit) reads as Stable, the setting's own default.
    private static UpdateChannel ChannelOf(IConfiguration configuration)
        => Enum.TryParse<UpdateChannel>(configuration[ChannelKey], ignoreCase: true, out var channel) && Enum.IsDefined(channel)
            ? channel
            : UpdateChannel.Stable;

    private UpdatePlan? _feedPlan;

    /// <summary>The feed this check uses: rebuilt when the settings now ask for something else.</summary>
    private IUpdateFeed? CurrentFeed()
    {
        if (FeedFactory is not { } factory)
            return Feed;

        var plan = ReadPlan(configuration);
        lock (_gate)
        {
            if (Feed is null || _feedPlan != plan)
            {
                Feed = factory(plan);
                _feedPlan = plan;
            }

            return Feed;
        }
    }

    /// <summary>Builds the feed for a plan; set at launch for an installed copy, and by tests. A check whose plan
    /// differs from the feed's builds a new one, so a channel switched in App Settings counts at once.</summary>
    internal Func<UpdatePlan, IUpdateFeed>? FeedFactory { get; set; }

    /// <summary>A newer release the host has been told about, with automatic updates off; else null.</summary>
    public string? AvailableVersion { get; private set; }

    /// <summary>Raised when <see cref="AvailableVersion"/> or the manual check's state changes.</summary>
    public event Action? Changed;

    /// <summary>Where the manual "Check for updates" stands, for the App Settings page.</summary>
    public enum UpdateStatus
    {
        /// <summary>Not asked yet this run.</summary>
        Idle,

        /// <summary>Not an installed copy (a dev run or a loose publish), so there is no feed to ask.</summary>
        Unavailable,

        /// <summary>Asking the feed.</summary>
        Checking,

        /// <summary>This is the latest release.</summary>
        UpToDate,

        /// <summary>Downloading <see cref="StatusVersion"/>; <see cref="Progress"/> says how far.</summary>
        Downloading,

        /// <summary><see cref="StatusVersion"/> is downloaded and installs when KHost next closes or starts.</summary>
        Ready,

        /// <summary>The check or the download failed; <see cref="StatusMessage"/> says why.</summary>
        Failed,
    }

    /// <summary>The manual check's state.</summary>
    public UpdateStatus Status { get; private set; }

    /// <summary>Percent downloaded, while <see cref="Status"/> is <see cref="UpdateStatus.Downloading"/>.</summary>
    public int Progress { get; private set; }

    /// <summary>The release being downloaded or ready.</summary>
    public string? StatusVersion { get; private set; }

    /// <summary>Why the last check failed.</summary>
    public string? StatusMessage { get; private set; }

    /// <summary>True when the ready update installs as KHost closes (automatic updates off), false when it
    /// installs as KHost next starts.</summary>
    public bool InstallsOnClose { get; private set; }

    /// <summary>The installed copy's feed, once the launch check has found one. Internal so tests can stand one in.</summary>
    internal IUpdateFeed? Feed { get; set; }

    private readonly Lock _gate = new();
    private Task? _manual;

    // The launch check, so the button can join its download rather than start a second one beside it.
    private Task? _launch;
    private string? _launchDownloading;
    private string? _launchDownloaded;
    private volatile bool _joinedLaunch;

    /// <summary>Whether this run checks the feed.</summary>
    internal static bool ShouldCheck(string? feedUrl, bool isInstalled) => isInstalled && !string.IsNullOrWhiteSpace(feedUrl);

    /// <summary>Whether Velopack may install a downloaded update as KHost starts: the App Setting, read straight
    /// from the settings overlay because it is needed before the host (and its configuration) exists.</summary>
    /// <remarks>On when the file or the value is missing or unreadable, as the setting itself is.</remarks>
    internal static bool AutomaticAtStartup(string overlayPath)
    {
        try
        {
            if (!File.Exists(overlayPath)) return true;

            var automatic = JsonNode.Parse(File.ReadAllText(overlayPath))?[SectionName]?[AutomaticName];
            return automatic is null || automatic.GetValue<bool>();
        }
        catch (Exception)
        {
            // A hand-edited file that does not parse must not stop KHost starting, nor stop it updating.
            return true;
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var feedUrl = configuration[FeedUrlKey];
        var manager = string.IsNullOrWhiteSpace(feedUrl) ? null : new UpdateManager(CreateSource(feedUrl));
        if (!ShouldCheck(feedUrl, manager?.IsInstalled == true))
        {
            logger.LogInformation("Update checks off: {Reason}",
                string.IsNullOrWhiteSpace(feedUrl) ? $"no {FeedUrlKey}" : "not a Velopack install");
            return;
        }

        FeedFactory = plan => new VelopackFeed(new UpdateManager(CreateSource(feedUrl!, plan.IncludeTestBuilds)));
        logger.LogInformation("Updates from the {Channel} channel", ChannelOf(configuration));
        await CheckAsync(CurrentFeed()!, AutomaticSetting);
    }

    /// <summary>Where updates are read from. A GitHub feed is read release by release (the newest ten that apply,
    /// see <see cref="GithubReleasesSource"/>), so a copy
    /// several versions behind finds every small update in between, each from the release it is attached to, and
    /// steps through them instead of downloading the whole package. Any other URL is one web feed, anything else a
    /// folder.</summary>
    /// <remarks>Both the repository's own URL and its <c>releases/latest/download</c> folder, which older settings
    /// name, read as the repository.</remarks>
    internal static IUpdateSource CreateSource(string feedUrl, bool includeTestBuilds = false)
    {
        if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return new SimpleFileSource(new DirectoryInfo(feedUrl));

        var host = uri.Host.ToLowerInvariant();
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (host is "github.com" or "www.github.com" && parts.Length >= 2)
        {
            var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
            if (repo.Length > 0)
                return new GithubReleasesSource($"https://github.com/{parts[0]}/{repo}", includeTestBuilds);
        }

        return new SimpleWebSource(uri);
    }

    private bool AutomaticSetting => configuration.GetValue<bool?>(AutomaticKey) ?? true;

    /// <summary>The App Settings button: checks the feed now and downloads anything newer, showing progress.</summary>
    /// <remarks>Pressed again while one is running, it joins that one rather than starting a second download. With
    /// automatic updates off nothing installs at start, so a download the host asked for is set to install as KHost
    /// closes; with them on, the next start installs it as it always does. Never restarts KHost.</remarks>
    public Task CheckNowAsync(bool? automatic = null)
    {
        lock (_gate)
        {
            if (_manual is { IsCompleted: false })
                return _manual;
            return _manual = RunManualAsync(automatic ?? AutomaticSetting);
        }
    }

    private async Task RunManualAsync(bool automatic)
    {
        if (CurrentFeed() is not { } feed)
        {
            SetStatus(UpdateStatus.Unavailable);
            return;
        }

        if (await JoinLaunchCheckAsync() is { } downloaded)
        {
            StatusVersion = downloaded;
            InstallsOnClose = !automatic;
            logger.LogInformation("Update {Version} downloaded by the launch check", downloaded);
            SetStatus(UpdateStatus.Ready, 100);
            return;
        }

        try
        {
            SetStatus(UpdateStatus.Checking);
            if (await feed.CheckAsync() is not { } version)
            {
                SetStatus(UpdateStatus.UpToDate);
                return;
            }

            StatusVersion = version;
            SetStatus(UpdateStatus.Downloading, 0);
            await feed.DownloadAsync(percent => SetStatus(UpdateStatus.Downloading, percent));
            // Held until KHost closes (StopAsync): Velopack's installer waits only a minute for KHost to exit, then
            // replaces it anyway, so starting it now would swap the app out from under a running show.
            InstallsOnClose = !automatic;

            logger.LogInformation("Update {Version} downloaded on request", version);
            SetStatus(UpdateStatus.Ready, 100);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Manual update check failed");
            StatusMessage = ex.Message;
            SetStatus(UpdateStatus.Failed);
        }
    }

    /// <summary>Waits out a launch check still running, showing its download as the button's own (two downloads
    /// of one package side by side fight over the same partial file). The version it downloaded, or null when
    /// none was running or it downloaded nothing, so the button checks for itself.</summary>
    private async Task<string?> JoinLaunchCheckAsync()
    {
        Task? launch;
        lock (_gate)
        {
            launch = _launch;
            if (launch is not { IsCompleted: false })
                return null;

            _joinedLaunch = true;
            if (_launchDownloading is { } version)
            {
                StatusVersion = version;
                SetStatus(UpdateStatus.Downloading, 0);
            }
            else
            {
                SetStatus(UpdateStatus.Checking);
            }
        }

        // Never throws: the launch check logs its own failures.
        await launch;

        return _launchDownloaded;
    }

    /// <inheritdoc />
    /// <remarks>KHost is closing: with automatic updates off, a download the host asked for is installed now, by
    /// Velopack's installer once this process has exited. With them on, the next start installs it.</remarks>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        if (Status != UpdateStatus.Ready || !InstallsOnClose || Feed is not { } feed)
            return;

        try
        {
            logger.LogInformation("Installing update {Version} as KHost closes", StatusVersion);
            feed.InstallOnExit();
        }
        catch (Exception ex)
        {
            // Closing must never fail over an update; the download stays for the next try.
            logger.LogWarning(ex, "Could not start installing update {Version}", StatusVersion);
        }
    }

    private void SetStatus(UpdateStatus status, int progress = 0)
    {
        // Velopack reports every few percent; only a change is worth a redraw.
        if (Status == status && Progress == progress)
            return;

        Status = status;
        Progress = progress;
        Changed?.Invoke();
    }

    /// <summary>The one check a run makes: download what is newer, or with <paramref name="automatic"/> off only
    /// say it exists.</summary>
    internal Task CheckAsync(IUpdateFeed feed, bool automatic)
    {
        lock (_gate)
            return _launch = RunLaunchCheckAsync(feed, automatic);
    }

    private async Task RunLaunchCheckAsync(IUpdateFeed feed, bool automatic)
    {
        try
        {
            if (await feed.CheckAsync() is not { } version)
            {
                logger.LogInformation("No update available");
                return;
            }

            if (!automatic)
            {
                logger.LogInformation("Update {Version} available; automatic updates are off, so it is not downloaded", version);
                MarkAvailable(version);
                return;
            }

            lock (_gate)
            {
                _launchDownloading = version;
                if (_joinedLaunch)
                {
                    StatusVersion = version;
                    SetStatus(UpdateStatus.Downloading, 0);
                }
            }

            // Progress shows only once the button has joined; until then nothing shows mid-show.
            await feed.DownloadAsync(percent =>
            {
                if (_joinedLaunch)
                    SetStatus(UpdateStatus.Downloading, percent);
            });
            _launchDownloaded = version;
            logger.LogInformation("Update {Version} downloaded; it installs when KHost next starts", version);
        }
        catch (Exception ex)
        {
            // A feed that is down or a bad download must not take the host with it.
            logger.LogWarning(ex, "Update check failed");
        }
    }

    /// <summary>Records <paramref name="version"/> as available, and says so.</summary>
    /// <remarks>Internal so a test can stand in for a real check.</remarks>
    internal void MarkAvailable(string version)
    {
        AvailableVersion = version;
        Changed?.Invoke();
    }

    /// <summary>The two feed operations the check needs, so tests can stand in for Velopack.</summary>
    internal interface IUpdateFeed
    {
        /// <summary>The newer release's version, or null when this is the latest.</summary>
        Task<string?> CheckAsync();

        /// <summary>Downloads the release the last check found, reporting percent done.</summary>
        Task DownloadAsync(Action<int>? progress = null);

        /// <summary>Starts Velopack's installer for the downloaded release, which waits for KHost to exit (a minute at
        /// most) and does not start it again. Call only as KHost closes.</summary>
        void InstallOnExit();
    }

    private sealed class VelopackFeed(UpdateManager manager) : IUpdateFeed
    {
        private UpdateInfo? _found;

        public async Task<string?> CheckAsync()
        {
            _found = await manager.CheckForUpdatesAsync();
            return _found?.TargetFullRelease.Version.ToString();
        }

        public Task DownloadAsync(Action<int>? progress = null)
            => _found is null ? Task.CompletedTask : manager.DownloadUpdatesAsync(_found, progress);

        public void InstallOnExit()
        {
            if (_found is not null)
                manager.WaitExitThenApplyUpdates(_found.TargetFullRelease, silent: true, restart: false);
        }
    }
}
