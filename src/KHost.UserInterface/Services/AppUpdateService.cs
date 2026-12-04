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
    /// <summary>The feed: a folder, an http(s) URL or a GitHub repository URL. Empty turns update checks off.</summary>
    public const string FeedUrlKey = "Updates:FeedUrl";

    /// <summary>The App Setting: download and install updates by themselves. On when unset.</summary>
    public const string AutomaticKey = "Updates:Automatic";

    /// <summary>A newer release the host has been told about, with automatic updates off; else null.</summary>
    public string? AvailableVersion { get; private set; }

    /// <summary>Raised when <see cref="AvailableVersion"/> changes.</summary>
    public event Action? Changed;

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

            var automatic = JsonNode.Parse(File.ReadAllText(overlayPath))?["Updates"]?["Automatic"];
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

        await CheckAsync(new VelopackFeed(manager!), configuration.GetValue<bool?>(AutomaticKey) ?? true);
    }

    /// <summary>Where updates are read from. A GitHub feed is read release by release (the newest ten), so a copy
    /// several versions behind finds every small update in between, each from the release it is attached to, and
    /// steps through them instead of downloading the whole package. Any other URL is one web feed, anything else a
    /// folder.</summary>
    /// <remarks>Both the repository's own URL and its <c>releases/latest/download</c> folder, which older settings
    /// name, read as the repository.</remarks>
    internal static IUpdateSource CreateSource(string feedUrl)
    {
        if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return new SimpleFileSource(new DirectoryInfo(feedUrl));

        var host = uri.Host.ToLowerInvariant();
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (host is "github.com" or "www.github.com" && parts.Length >= 2)
        {
            var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
            if (repo.Length > 0)
                return new GithubSource($"https://github.com/{parts[0]}/{repo}", accessToken: null, prerelease: false);
        }

        return new SimpleWebSource(uri);
    }

    /// <summary>The one check a run makes: download what is newer, or with <paramref name="automatic"/> off only
    /// say it exists.</summary>
    internal async Task CheckAsync(IUpdateFeed feed, bool automatic)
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

            await feed.DownloadAsync();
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

        /// <summary>Downloads the release the last check found.</summary>
        Task DownloadAsync();
    }

    private sealed class VelopackFeed(UpdateManager manager) : IUpdateFeed
    {
        private UpdateInfo? _found;

        public async Task<string?> CheckAsync()
        {
            _found = await manager.CheckForUpdatesAsync();
            return _found?.TargetFullRelease.Version.ToString();
        }

        public Task DownloadAsync() => _found is null ? Task.CompletedTask : manager.DownloadUpdatesAsync(_found);
    }
}
