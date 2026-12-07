using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

public class AppSettingsPageBetaTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageBetaTests()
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
    public void CloseDialogsOnOutsideClick_IsOffUntilTurnedOn()
        => Assert.False(Render<AppSettingsPage>().Find("input#close-dialogs-outside-click").HasAttribute("checked"));

    [Fact]
    public async Task CloseDialogsOnOutsideClick_TurnedOn_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("input#close-dialogs-outside-click").Change(true);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.CloseDialogsOnOutsideClick));
    }

    /// <summary>The two "ask before removing" ticks are the host's own habit at the console, so they
    /// sit with the other Interface settings rather than on a venue.</summary>
    [Theory]
    [InlineData("input#prompt-before-removing-singer")]
    [InlineData("input#prompt-before-removing-song")]
    public void AskBeforeRemoving_IsOnUntilTurnedOff_AndSitsInInterface(string selector)
    {
        var tick = Render<AppSettingsPage>().Find(selector);

        Assert.True(tick.HasAttribute("checked"));
        Assert.Equal("Interface", tick.Closest(".kh-app-settings__panel")!.QuerySelector(".kh-card__title")!.TextContent.Trim());
    }

    [Fact]
    public async Task AskBeforeRemoving_TurnedOff_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("input#prompt-before-removing-singer").Change(false);
        page.Find("input#prompt-before-removing-song").Change(false);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => !s.PromptBeforeRemovingSinger && !s.PromptBeforeRemovingPerformance));
    }

    [Fact]
    public void SkipASilentIntro_IsOnUntilTurnedOff_AndSitsInPlayback()
    {
        var tick = Render<AppSettingsPage>().Find("input#trim-silent-intros");

        Assert.True(tick.HasAttribute("checked"));
        Assert.Equal("Playback", tick.Closest(".kh-app-settings__panel")!.QuerySelector(".kh-card__title")!.TextContent.Trim());
    }

    [Fact]
    public async Task SkipASilentIntro_TurnedOff_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("input#trim-silent-intros").Change(false);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => !s.TrimSilentIntros));
    }

    [Fact]
    public void MixerHelp_IsOffUntilTurnedOn()
        => Assert.False(Render<AppSettingsPage>().Find("input#beta-mixer-help").HasAttribute("checked"));

    [Fact]
    public async Task MixerHelp_TurnedOn_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("input#beta-mixer-help").Change(true);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.MixerHelp));
    }

    [Fact]
    public void ShortMode_IsOffUntilTurnedOn()
        => Assert.False(Render<AppSettingsPage>().Find("input#beta-short-mode").HasAttribute("checked"));

    [Fact]
    public async Task ShortMode_TurnedOn_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find("input#beta-short-mode").Change(true);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.ShortMode));
    }

    [Fact]
    public void BetaPanel_SaysItsFeaturesAreStillBeingTried()
    {
        var panel = Render<AppSettingsPage>().FindAll(".kh-app-settings__panel")
            .Single(p => p.QuerySelector(".kh-card__title")!.TextContent.Trim() == "Beta");

        Assert.NotNull(panel.QuerySelector(".bi-cone-striped"));
        // Spaced like every panel's opening line (Lyrics), not jammed against the header.
        Assert.Contains("may change", panel.QuerySelector(".kh-card__body > p.kh-app-settings__intro")!.TextContent);
    }
}
