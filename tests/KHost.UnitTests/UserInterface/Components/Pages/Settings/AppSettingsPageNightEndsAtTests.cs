using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

public class AppSettingsPageNightEndsAtTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private AppSettings _stored = new();

    public AppSettingsPageNightEndsAtTests()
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
    public void NightEndsAt_OffersEveryHour_WithFourAmChosenByDefault()
    {
        var page = Render<AppSettingsPage>();

        var options = page.FindAll("select#night-ends-at option");

        Assert.Equal(24, options.Count);
        Assert.Equal("12:00 am", options[0].TextContent.Trim());
        Assert.Equal("12:00 pm", options[12].TextContent.Trim());
        Assert.Equal("11:00 pm", options[23].TextContent.Trim());
        Assert.Equal("240", page.Find("select#night-ends-at").GetAttribute("value"));
        Assert.Equal("4:00 am", options.Single(o => o.GetAttribute("value") == "240").TextContent.Trim());
    }

    [Fact]
    public void NightEndsAt_SaysWhatTonightCountsFrom_UnderTheControl()
    {
        var page = Render<AppSettingsPage>();

        var row = page.Find("select#night-ends-at").Closest(".kh-app-settings__row")!;
        var note = row.NextElementSibling!.QuerySelector(".kh-note")!;
        var text = string.Join(' ', note.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("tips, songs sung tonight and the first-time boost", text);
        Assert.Contains("Default 4:00 am", text);
    }

    [Fact]
    public async Task NightEndsAt_AChoiceMade_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("select#night-ends-at").Change("360");
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.NightEndsAt == new TimeOnly(6, 0)));
    }

    [Fact]
    public void NightEndsAt_AHandEditedTimeBetweenHours_IsShownRatherThanBlank()
    {
        _stored = new AppSettings { NightEndsAt = new TimeOnly(4, 30) };

        var page = Render<AppSettingsPage>();

        Assert.Equal("270", page.Find("select#night-ends-at").GetAttribute("value"));
        Assert.Contains(page.FindAll("select#night-ends-at option"), o => o.TextContent.Trim() == "4:30 am");
    }
}
