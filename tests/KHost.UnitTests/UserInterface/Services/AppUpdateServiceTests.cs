using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services;

public sealed class AppUpdateServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "khost-update-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeFeed _feed = new();
    private readonly AppUpdateService _service = new(new ConfigurationBuilder().Build(), NullLogger<AppUpdateService>.Instance);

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
        var source = Assert.IsType<Velopack.Sources.GithubSource>(AppUpdateService.CreateSource(feedUrl));

        Assert.Equal("https://github.com/riddlemd/KHost", source.RepoUri.ToString().TrimEnd('/'));
        Assert.False(source.Prerelease);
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

    /// <summary>Pressed while the launch check is still downloading: one download, not two side by side.</summary>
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
        public bool Fail { get; set; }
        public int Downloads { get; private set; }
        public int InstallsOnExit { get; private set; }
        public int[] ProgressSteps { get; set; } = [];
        public TaskCompletionSource? Hold { get; set; }

        public Task<string?> CheckAsync() => Fail ? throw new HttpRequestException("feed down") : Task.FromResult(Newer);

        public async Task DownloadAsync(Action<int>? progress = null)
        {
            Downloads++;
            foreach (var step in ProgressSteps)
                progress?.Invoke(step);
            if (Hold is not null)
                await Hold.Task;
        }

        public void InstallOnExit() => InstallsOnExit++;
    }
}
