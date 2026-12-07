using Bunit;
using KHost.Domain.Services.BreakMusic;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

// One choice, not several checkboxes: a new track and carrying on with the same one can't both be on.
public class AppSettingsPageBreakMusicDuringSongTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageBreakMusicDuringSongTests()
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
    public void DuringSong_StartsOnTodaysBehaviour()
    {
        var page = Render<AppSettingsPage>();

        Assert.Equal(nameof(BreakMusicDuringSong.SameTrack), page.Find("select#break-music-during-song").GetAttribute("value"));
    }

    [Fact]
    public void DuringSong_OffersEachChoiceOnce()
    {
        var page = Render<AppSettingsPage>();

        var options = page.FindAll("select#break-music-during-song option").Select(o => o.GetAttribute("value")).ToList();

        Assert.Equal(Enum.GetNames<BreakMusicDuringSong>(), options);
    }

    [Fact]
    public async Task DuringSong_NewTrackChosen_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("select#break-music-during-song").Change(nameof(BreakMusicDuringSong.NewTrack));
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.BreakMusicDuringSong == BreakMusicDuringSong.NewTrack));
    }

    [Fact]
    public async Task DuringSong_KeepPlayingSilentChosen_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("select#break-music-during-song").Change(nameof(BreakMusicDuringSong.KeepPlayingSilent));
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.BreakMusicDuringSong == BreakMusicDuringSong.KeepPlayingSilent));
    }

    [Fact]
    public void DuringSong_EachChoiceSaysWhatHappens()
    {
        var page = Render<AppSettingsPage>();

        var labels = page.FindAll("select#break-music-during-song option").Select(o => o.TextContent.Trim()).ToList();

        Assert.Equal(
            ["Stop it, then carry on with the same track", "Stop it, then play a new track", "Keep it playing, silent"],
            labels);
    }

    [Fact]
    public void TheOldNewTrackCheckbox_IsGone()
    {
        var page = Render<AppSettingsPage>();

        Assert.Empty(page.FindAll("input#break-music-skip-after-song"));
    }
}
