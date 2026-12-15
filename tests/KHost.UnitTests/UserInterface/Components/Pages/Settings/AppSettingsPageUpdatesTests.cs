using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The "Check for updates" button beside App Settings → Updates → Update automatically.</summary>
public class AppSettingsPageUpdatesTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppUpdateService _updates = new(new ConfigurationBuilder().Build(), NullLogger<AppUpdateService>.Instance);
    private readonly StubFeed _feed = new();

    public AppSettingsPageUpdatesTests()
    {
        this.AddKHostTestDefaults();

        Services.AddNewVenuesSection();
        _settings.Current.Returns(_ => new AppSettings());
        _settings.DefaultMediaDirectory.Returns("/karaoke");
        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddBreakMusicSection();
        Services.AddSingleton(_updates);
    }

    /// <summary>Beside the checkbox, in the same row, so the two update controls read as one.</summary>
    [Fact]
    public void TheButton_SitsInTheUpdateAutomaticallyRow()
    {
        var page = Render<AppSettingsPage>();

        var row = page.Find("#automatic-updates").Closest(".kh-app-settings__row")!;
        Assert.NotNull(row.QuerySelector("button#check-for-updates"));
        Assert.Equal("Check for updates", page.Find("#check-for-updates").TextContent.Trim());
    }

    [Fact]
    public void Pressed_WithNothingNewer_SaysUpToDate()
    {
        _updates.Feed = _feed;
        var page = Render<AppSettingsPage>();

        page.Find("#check-for-updates").Click();

        page.WaitForAssertion(() => Assert.Contains("KHost is up to date", page.Find("#update-status").TextContent));
    }

    /// <summary>While it downloads the host sees how far along it is, and can't start a second one.</summary>
    [Fact]
    public void Pressed_WithANewerRelease_ShowsProgress_ThenWhenItInstalls()
    {
        _updates.Feed = _feed;
        _feed.Newer = "9.9.9";
        _feed.Hold = new TaskCompletionSource();
        var page = Render<AppSettingsPage>();

        page.Find("#check-for-updates").Click();
        _feed.Report(42);

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Downloading KHost 9.9.9: 42%", page.Find("#update-status").TextContent);
            Assert.True(page.Find("#check-for-updates").HasAttribute("disabled"));
        });

        _feed.Hold.SetResult();

        page.WaitForAssertion(() =>
            Assert.Contains("KHost 9.9.9 is downloaded. It installs the next time KHost starts.", page.Find("#update-status").TextContent));
    }

    /// <summary>The button itself says what it is doing once pressed, not only a line further down the
    /// panel: greyed out alone reads as broken.</summary>
    [Fact]
    public void Pressed_WhileItAsks_TheButtonSaysChecking()
    {
        _updates.Feed = _feed;
        _feed.CheckHold = new TaskCompletionSource<string?>();
        var page = Render<AppSettingsPage>();

        page.Find("#check-for-updates").Click();

        page.WaitForAssertion(() =>
        {
            var button = page.Find("#check-for-updates");
            Assert.Equal("Checking…", button.TextContent.Trim());
            Assert.NotNull(button.QuerySelector(".kh-loader--spinner"));
            Assert.True(button.HasAttribute("disabled"));
            // Busy, so it draws at full strength rather than greyed out.
            Assert.Equal("true", button.GetAttribute("aria-busy"));
        });

        _feed.CheckHold.SetResult(null);

        page.WaitForAssertion(() =>
        {
            var button = page.Find("#check-for-updates");
            Assert.Equal("Check for updates", button.TextContent.Trim());
            Assert.Null(button.QuerySelector(".kh-loader"));
            Assert.False(button.HasAttribute("disabled"));
            Assert.Equal("false", button.GetAttribute("aria-busy"));
        });
    }

    [Fact]
    public void Pressed_WhileItDownloads_TheButtonShowsHowFarAlong()
    {
        _updates.Feed = _feed;
        _feed.Newer = "9.9.9";
        _feed.Hold = new TaskCompletionSource();
        var page = Render<AppSettingsPage>();

        page.Find("#check-for-updates").Click();
        _feed.Report(42);

        page.WaitForAssertion(() =>
        {
            var button = page.Find("#check-for-updates");
            Assert.Equal("Downloading 42%", button.TextContent.Trim());
            Assert.NotNull(button.QuerySelector(".kh-loader--spinner"));
        });

        _feed.Hold.SetResult();

        page.WaitForAssertion(() => Assert.Equal("Check for updates", page.Find("#check-for-updates").TextContent.Trim()));
    }

    [Fact]
    public void Pressed_OnACopyThatIsNotInstalled_SaysItCannotUpdate()
    {
        var page = Render<AppSettingsPage>();

        page.Find("#check-for-updates").Click();

        page.WaitForAssertion(() => Assert.Contains("Only an installed copy of KHost can update", page.Find("#update-status").TextContent));
    }

    private sealed class StubFeed : AppUpdateService.IUpdateFeed
    {
        public bool IsDowngrade => false;
        public string? InstalledVersion => null;

        private Action<int>? _progress;

        public string? Newer { get; set; }
        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource<string?>? CheckHold { get; set; }

        public Task<string?> CheckAsync() => CheckHold?.Task ?? Task.FromResult(Newer);

        public async Task DownloadAsync(Action<int>? progress = null)
        {
            _progress = progress;
            if (Hold is not null)
                await Hold.Task;
        }

        public void Report(int percent) => _progress?.Invoke(percent);

        public void InstallOnExit()
        {
        }
    }
}
