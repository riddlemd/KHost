using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services;

public sealed class AppUpdateServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "khost-update-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeFeed _feed = new();
    private readonly AppUpdateService _service;

    public AppUpdateServiceTests()
    {
        _service = new(new ConfigurationBuilder().Build(), NullLogger<AppUpdateService>.Instance, _directory);
        _feed.CacheDirectory = _directory;
    }

    [Theory]
    [InlineData("https://example.com/releases", true, true)]
    [InlineData("https://example.com/releases", false, false)]
    [InlineData(null, true, false)]
    [InlineData("", true, false)]
    [InlineData("   ", true, false)]
    public void Given_AFeedAndAnInstall_When_DecidingToCheck_Then_OnlyAVelopackInstallWithAFeedChecks(string? feedUrl, bool isInstalled, bool expected)
        => Assert.Equal(expected, AppUpdateService.ShouldCheck(feedUrl, isInstalled));

    /// <summary>On: downloaded quietly, for Velopack to install as KHost next starts; nothing shows mid-show.</summary>
    [Fact]
    public async Task Automatic_ANewerRelease_IsDownloaded_AndNothingShows()
    {
        _feed.Newer = "9.9.9";
        var changed = 0;
        _service.Changed += () => changed++;

        await _service.CheckAsync(_feed, automatic: true);

        Assert.Equal(1, _feed.Downloads);
        Assert.Null(_service.AvailableVersion);
        Assert.Equal(0, changed);
    }

    /// <summary>Off: the host hears there is one, and nothing is fetched or installed.</summary>
    [Fact]
    public async Task NotAutomatic_ANewerRelease_IsShown_AndNotDownloaded()
    {
        _feed.Newer = "9.9.9";
        var changed = 0;
        _service.Changed += () => changed++;

        await _service.CheckAsync(_feed, automatic: false);

        Assert.Equal(0, _feed.Downloads);
        Assert.Equal("9.9.9", _service.AvailableVersion);
        Assert.Equal(1, changed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoNewerRelease_DoesNothing(bool automatic)
    {
        await _service.CheckAsync(_feed, automatic);

        Assert.Equal(0, _feed.Downloads);
        Assert.Null(_service.AvailableVersion);
    }

    /// <summary>A feed that is down must not take the host with it.</summary>
    [Fact]
    public async Task AFailingFeed_IsLoggedNotThrown()
    {
        _feed.Fail = true;

        await _service.CheckAsync(_feed, automatic: true);

        Assert.Null(_service.AvailableVersion);
    }

    // --- where updates come from ---

    /// <summary>A GitHub feed is read release by release, so a copy several versions behind finds every small
    /// update in between, wherever each one is attached, rather than only the newest release's list.</summary>
    [Theory]
    [InlineData("https://github.com/riddlemd/KHost/releases/latest/download")]
    [InlineData("https://github.com/riddlemd/KHost")]
    [InlineData("https://GitHub.com/riddlemd/KHost.git/")]
    public void CreateSource_AGitHubFeed_WalksEveryRelease(string feedUrl)
    {
        var source = Assert.IsType<GithubReleasesSource>(AppUpdateService.CreateSource(feedUrl));

        Assert.Equal("https://github.com/riddlemd/KHost", source.RepoUri.ToString().TrimEnd('/'));
        Assert.False(source.Prerelease);
    }

    /// <summary>Only the Test channel reads GitHub's prereleases, the test builds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateSource_AGitHubFeed_ReadsTestBuildsOnlyOnTheTestChannel(bool includeTestBuilds)
    {
        var source = Assert.IsType<GithubReleasesSource>(
            AppUpdateService.CreateSource("https://github.com/riddlemd/KHost", includeTestBuilds));

        Assert.Equal(includeTestBuilds, source.Prerelease);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("Stable", false)]
    [InlineData("Test", true)]
    [InlineData("test", true)]
    [InlineData("Nightly", false)]
    public void ReadPlan_TheChannelSetting_DecidesWhetherTestBuildsAreRead(string? channel, bool includeTestBuilds)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AppUpdateService.ChannelKey] = channel })
            .Build();

        Assert.Equal(includeTestBuilds, AppUpdateService.ReadPlan(configuration).IncludeTestBuilds);
    }

    /// <summary>Switched in App Settings, the channel counts from the next check: the button asks the right
    /// releases without waiting for a restart.</summary>
    [Fact]
    public async Task CheckNow_AfterTheChannelChanged_AsksTheNewChannel()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var service = new AppUpdateService(configuration, NullLogger<AppUpdateService>.Instance);
        var asked = new List<bool>();
        service.FeedFactory = plan => { asked.Add(plan.IncludeTestBuilds); return _feed; };

        await service.CheckNowAsync();
        configuration[AppUpdateService.ChannelKey] = nameof(UpdateChannel.Test);
        await service.CheckNowAsync();
        await service.CheckNowAsync();

        Assert.Equal([false, true], asked);
    }

    [Fact]
    public void CreateSource_AnotherWebFeed_IsReadAsIs()
        => Assert.IsType<Velopack.Sources.SimpleWebSource>(AppUpdateService.CreateSource("https://updates.example.com/khost"));

    [Fact]
    public void CreateSource_AFolder_IsReadFromDisk()
        => Assert.IsType<Velopack.Sources.SimpleFileSource>(AppUpdateService.CreateSource(Path.Combine(_directory, "feed")));

    // --- the manual "Check for updates" button ---

    /// <summary>A dev run or a loose copy has no feed to ask: the button says so instead of pretending.</summary>
    [Fact]
    public async Task CheckNow_NotAnInstall_SaysUpdatesAreUnavailable()
    {
        await _service.CheckNowAsync();

        Assert.Equal(AppUpdateService.UpdateStatus.Unavailable, _service.Status);
    }

    [Fact]
    public async Task CheckNow_NothingNewer_SaysUpToDate()
    {
        _service.Feed = _feed;

        await _service.CheckNowAsync();

        Assert.Equal(AppUpdateService.UpdateStatus.UpToDate, _service.Status);
        Assert.Equal(0, _feed.Downloads);
    }

    /// <summary>A slow connection shows how far along it is, then that it is ready.</summary>
    [Fact]
    public async Task CheckNow_ANewerRelease_DownloadsShowingProgress_ThenIsReady()
    {
        _service.Feed = _feed;
        _feed.Newer = "9.9.9";
        _feed.ProgressSteps = [10, 55, 100];
        var seen = new List<(AppUpdateService.UpdateStatus, int)>();
        _service.Changed += () => seen.Add((_service.Status, _service.Progress));

        await _service.CheckNowAsync(automatic: true);

        Assert.Contains((AppUpdateService.UpdateStatus.Downloading, 55), seen);
        Assert.Equal(AppUpdateService.UpdateStatus.Ready, _service.Status);
        Assert.Equal("9.9.9", _service.StatusVersion);
        Assert.Equal(1, _feed.Downloads);
    }

    /// <summary>With automatic updates off nothing installs at start, so a download the host asked for installs as
    /// KHost closes; with them on, the next start installs it as always. Velopack's installer waits only a minute
    /// for KHost to exit before replacing it anyway, so it must not be started until KHost is actually closing:
    /// started at download time, it swapped the app out from under a running KHost.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task CheckNow_Downloaded_InstallsOnlyOnceKHostIsClosing(bool automatic, int installsOnClose)
    {
        _service.Feed = _feed;
        _feed.Newer = "9.9.9";

        await _service.CheckNowAsync(automatic);
        Assert.Equal(0, _feed.InstallsOnExit);

        await _service.StopAsync(CancellationToken.None);
        Assert.Equal(installsOnClose, _feed.InstallsOnExit);
    }

    [Fact]
    public async Task CheckNow_AFailingFeed_SaysItFailed_AndCanBeTriedAgain()
    {
        _service.Feed = _feed;
        _feed.Fail = true;

        await _service.CheckNowAsync();
        Assert.Equal(AppUpdateService.UpdateStatus.Failed, _service.Status);
        Assert.Contains("feed down", _service.StatusMessage);

        _feed.Fail = false;
        await _service.CheckNowAsync();
        Assert.Equal(AppUpdateService.UpdateStatus.UpToDate, _service.Status);
    }

    /// <summary>Pressed twice: the second press joins the first one's download.</summary>
    [Fact]
    public async Task CheckNow_WhileADownloadIsRunning_JoinsIt()
    {
        _service.Feed = _feed;
        _feed.Newer = "9.9.9";
        _feed.Hold = new TaskCompletionSource();

        var first = _service.CheckNowAsync();
        var second = _service.CheckNowAsync();
        _feed.Hold.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, _feed.Downloads);
    }

    /// <summary>Pressed while the launch check (automatic on) is still downloading: the button joins that
    /// download, shows it, and reports it ready, rather than fetching the same package a second time beside it.</summary>
    [Fact]
    public async Task CheckNow_WhileTheLaunchDownloadIsRunning_JoinsIt()
    {
        _service.Feed = _feed;
        _feed.Newer = "9.9.9";
        _feed.Hold = new TaskCompletionSource();

        var launch = _service.CheckAsync(_feed, automatic: true);
        var manual = _service.CheckNowAsync(automatic: true);

        Assert.Equal(AppUpdateService.UpdateStatus.Downloading, _service.Status);
        Assert.Equal("9.9.9", _service.StatusVersion);

        _feed.Hold.SetResult();
        await Task.WhenAll(launch, manual);

        Assert.Equal(1, _feed.Downloads);
        Assert.Equal(AppUpdateService.UpdateStatus.Ready, _service.Status);
        Assert.False(_service.InstallsOnClose);
    }

    /// <summary>The launch download it joined failed: the button tries again on its own.</summary>
    [Fact]
    public async Task CheckNow_JoiningALaunchDownloadThatFails_DownloadsItself()
    {
        _service.Feed = _feed;
        _feed.Newer = "9.9.9";
        _feed.Hold = new TaskCompletionSource();
        _feed.FailingDownloads = 1;

        var launch = _service.CheckAsync(_feed, automatic: true);
        var manual = _service.CheckNowAsync(automatic: true);
        _feed.Hold.SetResult();
        await Task.WhenAll(launch, manual);

        Assert.Equal(2, _feed.Downloads);
        Assert.Equal(1, _feed.MostAtOnce);
        Assert.Equal(AppUpdateService.UpdateStatus.Ready, _service.Status);
    }

    // --- going back to Stable from a test build ---

    [Theory]
    [InlineData("Stable", "true", true)]
    [InlineData("Stable", null, false)]
    [InlineData("Stable", "false", false)]
    [InlineData("Stable", "yes please", false)]
    [InlineData("Test", "true", false)]
    public void ReadPlan_GoesBackToStableOnlyWhenAskedOnStable(string channel, string? marker, bool downgrade)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AppUpdateService.ChannelKey] = channel,
                [AppUpdateService.DowngradeKey] = marker,
            })
            .Build();

        Assert.Equal(downgrade, AppUpdateService.ReadPlan(configuration).DowngradeToStable);
    }

    private void WriteCache()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), """{ "Updates": { "Channel": "Stable" } }""");
    }

    /// <summary>Velopack installs only newer releases as KHost starts, so an older stable one is installed as KHost
    /// closes, whatever the automatic setting, and only after the database and settings are backed up.</summary>
    [Fact]
    public async Task Launch_AStableReleaseOlderThanThisTestBuild_IsBackedUpThenInstalledAsKHostCloses()
    {
        WriteCache();
        _feed.Newer = "2.3.1";
        _feed.Downgrade = true;
        _feed.Installed = "2.4.0-beta.1";

        await _service.CheckAsync(_feed, automatic: true);
        Assert.Equal(0, _feed.InstallsOnExit);

        await _service.StopAsync(CancellationToken.None);

        Assert.Equal(1, _feed.InstallsOnExit);
        Assert.True(_feed.BackedUpBeforeInstall);
        Assert.Single(Directory.GetFiles(_directory, "settings.json.bak-pre-downgrade-2.4.0-beta.1-to-2.3.1-*"));
    }

    /// <summary>A newer release found at launch is still left for Velopack to install as KHost next starts.</summary>
    [Fact]
    public async Task Launch_ANewerRelease_IsNotInstalledAsKHostCloses()
    {
        _feed.Newer = "9.9.9";

        await _service.CheckAsync(_feed, automatic: true);
        await _service.StopAsync(CancellationToken.None);

        Assert.Equal(0, _feed.InstallsOnExit);
    }

    /// <summary>No backup, no downgrade: going back to an older release is only safe with one to fall back on.</summary>
    [Fact]
    public async Task Launch_TheBackupFails_TheOlderReleaseIsNotInstalled()
    {
        _service.BackUp = (_, _) => throw new IOException("disk full");
        _feed.Newer = "2.3.1";
        _feed.Downgrade = true;

        await _service.CheckAsync(_feed, automatic: true);
        await _service.StopAsync(CancellationToken.None);

        Assert.Equal(0, _feed.InstallsOnExit);
    }

    [Fact]
    public async Task CheckNow_AStableReleaseOlderThanThisTestBuild_InstallsAsKHostCloses_EvenWithAutomaticOn()
    {
        WriteCache();
        _service.Feed = _feed;
        _feed.Newer = "2.3.1";
        _feed.Downgrade = true;

        await _service.CheckNowAsync(automatic: true);

        Assert.True(_service.InstallsOnClose);
        await _service.StopAsync(CancellationToken.None);
        Assert.Equal(1, _feed.InstallsOnExit);
    }

    [Fact]
    public void AutomaticAtStartup_NoSettingsFile_IsOn()
        => Assert.True(AppUpdateService.AutomaticAtStartup(Path.Combine(_directory, "settings.json")));

    [Theory]
    [InlineData("""{ "Updates": { "Automatic": false } }""", false)]
    [InlineData("""{ "Updates": { "Automatic": true } }""", true)]
    [InlineData("""{ "Playback": { "StopFadeDuration": "00:00:05" } }""", true)]
    [InlineData("not json", true)]
    public void AutomaticAtStartup_ReadsTheOverlay(string json, bool expected)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, json);

        Assert.Equal(expected, AppUpdateService.AutomaticAtStartup(path));
    }

    public void Dispose()
    {
        _service.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class FakeFeed : AppUpdateService.IUpdateFeed
    {
        public string? Newer { get; set; }
        public bool Downgrade { get; set; }
        public string? Installed { get; set; } = "2.4.0-beta.1";
        public string? CacheDirectory { get; set; }
        public bool BackedUpBeforeInstall { get; private set; }
        public bool IsDowngrade => Downgrade && Newer is not null;
        public string? InstalledVersion => Installed;
        public bool Fail { get; set; }
        public int Downloads { get; private set; }
        public int InstallsOnExit { get; private set; }
        public int[] ProgressSteps { get; set; } = [];
        public TaskCompletionSource? Hold { get; set; }
        /// <summary>How many downloads still to fail, after the hold.</summary>
        public int FailingDownloads { get; set; }
        public int MostAtOnce { get; private set; }
        private int _running;

        public Task<string?> CheckAsync() => Fail ? throw new HttpRequestException("feed down") : Task.FromResult(Newer);

        public async Task DownloadAsync(Action<int>? progress = null)
        {
            Downloads++;
            MostAtOnce = Math.Max(MostAtOnce, ++_running);
            try
            {
                foreach (var step in ProgressSteps)
                    progress?.Invoke(step);
                if (Hold is not null)
                    await Hold.Task;
                if (FailingDownloads > 0)
                {
                    FailingDownloads--;
                    throw new HttpRequestException("download cut off");
                }
            }
            finally
            {
                _running--;
            }
        }

        public void InstallOnExit()
        {
            InstallsOnExit++;
            BackedUpBeforeInstall = CacheDirectory is not null
                && Directory.GetFiles(CacheDirectory, "settings.json.bak-pre-downgrade-*").Length > 0;
        }
    }
}
