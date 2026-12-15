using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>A refused save used to put the whole page back as stored, losing every other change the
/// host had made on it.</summary>
public class AppSettingsPageRefusalTests : BunitContext
{
    private const string LeadInGrace = "select#lead-in-grace";
    private const string ShowLyricsOffset = "#show-lyrics-offset";

    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageRefusalTests()
    {
        this.AddKHostTestDefaults();

        Services.AddNewVenuesSection();

        _settings.Current.Returns(_ => _stored with { });
        _settings.DefaultMediaDirectory.Returns("/karaoke");

        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddBreakMusicSection();
    }

    /// <summary>A refusal about one setting puts that one back, so it does not keep looking changed,
    /// and leaves the rest as typed.</summary>
    [Fact]
    public async Task ARefusalOfOneSetting_PutsOnlyThatOneBack()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>())
            .Returns(new AppSettingsSaveResult(false, "Not now", nameof(AppSettings.ShowLyricsOffsetControl)));
        var page = Render<AppSettingsPage>();

        EditBoth(page);
        await SaveAsync(page);

        Assert.False(page.Find(ShowLyricsOffset).HasAttribute("checked"));
        Assert.Equal("5", page.Find(LeadInGrace).GetAttribute("value"));
        Assert.Single(page.FindAll(".kh-app-settings__unsaved"));
    }

    /// <summary>A refusal of the save as a whole names no setting, so nothing typed is lost.</summary>
    [Fact]
    public async Task ARefusalOfTheWholeSave_KeepsEverythingTyped()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(new AppSettingsSaveResult(false, "Not now"));
        var page = Render<AppSettingsPage>();

        EditBoth(page);
        await SaveAsync(page);

        Assert.True(page.Find(ShowLyricsOffset).HasAttribute("checked"));
        Assert.Equal("5", page.Find(LeadInGrace).GetAttribute("value"));
        Assert.Single(page.FindAll(".kh-app-settings__unsaved"));
    }

    private static void EditBoth(IRenderedComponent<AppSettingsPage> page)
    {
        page.Find(LeadInGrace).Change("5");
        page.Find(ShowLyricsOffset).Change(true);
    }

    private static Task SaveAsync(IRenderedComponent<AppSettingsPage> page)
        => page.InvokeAsync(() => page.Find(".kh-app-settings__actions button").ClickAsync(new()));
}
