using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

// Stable unless the host chooses to get test builds early.
public class AppSettingsPageUpdateChannelTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageUpdateChannelTests()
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
    public void UpdateChannel_StartsOnStable()
    {
        var page = Render<AppSettingsPage>();

        Assert.Equal(nameof(UpdateChannel.Stable), page.Find("select#update-channel").GetAttribute("value"));
    }

    [Fact]
    public void UpdateChannel_OffersStableThenTest()
    {
        var page = Render<AppSettingsPage>();

        var options = page.FindAll("select#update-channel option").Select(o => (o.GetAttribute("value"), o.TextContent.Trim())).ToList();

        Assert.Equal([(nameof(UpdateChannel.Stable), "Stable"), (nameof(UpdateChannel.Test), "Test")], options);
    }

    [Fact]
    public async Task UpdateChannel_TestChosen_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("select#update-channel").Change(nameof(UpdateChannel.Test));
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.UpdateChannel == UpdateChannel.Test));
    }
}
