using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>"Idle visualization follows this computer's sound": a setting of this computer (its own
/// speakers), so it sits in App Settings beside the other screen rows; only a Windows screen can use it.</summary>
public class AppSettingsPageComputerSoundTests : BunitContext
{
    private const string Box = "input#idle-visualization-computer-sound";

    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageComputerSoundTests()
    {
        this.AddKHostTestDefaults();

        _settings.Current.Returns(_ => _stored with { });
        _settings.DefaultMediaDirectory.Returns("/karaoke");
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(new AppSettingsSaveResult(true));

        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddBreakMusicSection();
    }

    [Fact]
    public void Render_TheRow_IsOnUntilTurnedOff()
        => Assert.True(Render<AppSettingsPage>().Find(Box).HasAttribute("checked"));

    [Fact]
    public void Render_TheRow_SitsInScreens()
        => Assert.Equal("Screens", Render<AppSettingsPage>().Find(Box)
            .Closest(".kh-app-settings__panel")!.QuerySelector(".kh-card__title")!.TextContent.Trim());

    /// <summary>Elsewhere than Windows nothing listens, so the box can't be changed.</summary>
    [Fact]
    public void Render_TheRow_IsDisabledOnlyWhereTheScreenCannotListen()
        => Assert.Equal(!OperatingSystem.IsWindows(), Render<AppSettingsPage>().Find(Box).HasAttribute("disabled"));

    [Fact]
    public void Render_TheRowsNote_IsThisComputersOwn()
        => Assert.Equal(AppSettingsPage.ComputerSoundNote(OperatingSystem.IsWindows()),
            Render<AppSettingsPage>().Find(Box).Closest("label")!.NextElementSibling!.TextContent.Trim());

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ComputerSoundNote_SaysWindowsOnly_OnlyOffWindows(bool windows, bool saysWindowsOnly)
        => Assert.Equal(saysWindowsOnly, AppSettingsPage.ComputerSoundNote(windows).StartsWith("Windows only", StringComparison.Ordinal));

    [Fact]
    public async Task TheRow_TurnedOff_IsWhatSaveWrites()
    {
        var page = Render<AppSettingsPage>();

        page.Find(Box).Change(false);
        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => !s.IdleVisualizationFollowsComputerSound));
    }
}
