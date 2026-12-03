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

        public Task<string?> CheckAsync() => Fail ? throw new HttpRequestException("feed down") : Task.FromResult(Newer);

        public Task DownloadAsync()
        {
            Downloads++;
            return Task.CompletedTask;
        }
    }
}
