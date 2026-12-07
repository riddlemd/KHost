using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>Break music fading in under a singer's song as it ends: a Break music setting, off until
/// a host turns it on.</summary>
public class AppSettingsPageBreakMusicCrossfadeTests : BunitContext
{
    private const string Checkbox = "input#break-music-crossfade";

    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageBreakMusicCrossfadeTests()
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
    public void Crossfade_IsOffUntilTurnedOn()
    {
        var page = Render<AppSettingsPage>();

        Assert.False(page.Find(Checkbox).HasAttribute("checked"));
    }

    [Fact]
    public async Task Crossfade_TurnedOn_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find(Checkbox).Change(true);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.CrossfadeIntoBreakMusic));
    }

    [Fact]
    public void Crossfade_SitsInTheBreakMusicPanel_UnderItsOwnLabel()
    {
        var page = Render<AppSettingsPage>();

        var panel = page.Find(Checkbox).Closest(".kh-app-settings__panel");
        Assert.NotNull(panel);
        Assert.Equal("Break music", panel!.QuerySelector(".kh-card__title")!.TextContent.Trim());
        Assert.Contains("Fade in under the singer's ending", panel.TextContent);
    }
}
