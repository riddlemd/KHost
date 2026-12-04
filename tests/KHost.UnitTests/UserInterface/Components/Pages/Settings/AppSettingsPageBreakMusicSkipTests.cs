using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

public class AppSettingsPageBreakMusicSkipTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageBreakMusicSkipTests()
    {
        this.AddKHostTestDefaults();

        Services.AddNewVenuesSection();

        _settings.Current.Returns(_ => _stored with { });
        _settings.DefaultMediaDirectory.Returns("/karaoke");
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(new AppSettingsSaveResult(true));

        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddSearchSection();
        Services.AddBreakMusicSection();
    }

    [Fact]
    public void SkipAfterSong_IsOffUntilTurnedOn()
    {
        var page = Render<AppSettingsPage>();

        Assert.False(page.Find("input#break-music-skip-after-song").HasAttribute("checked"));
    }

    [Fact]
    public async Task SkipAfterSong_TurnedOn_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("input#break-music-skip-after-song").Change(true);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.BreakMusicSkipAfterSong));
    }
}
