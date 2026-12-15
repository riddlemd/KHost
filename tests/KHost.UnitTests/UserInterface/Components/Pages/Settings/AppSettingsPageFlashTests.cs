using System.Reflection;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>A save's result used to render as a banner at the top of the page, invisible once the
/// host had scrolled down; it now goes through the shared notice host instead.</summary>
public class AppSettingsPageFlashTests : BunitContext
{
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly AppSettings _stored = new();
    private const string SaveButton = ".kh-app-settings__actions button";

    public AppSettingsPageFlashTests()
    {
        this.AddKHostTestDefaults(flash: _flash);

        Services.AddNewVenuesSection();

        _settings.Current.Returns(_ => _stored with { });
        _settings.DefaultMediaDirectory.Returns("/karaoke");

        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddBreakMusicSection();
    }

    [Fact]
    public async Task Saving_RaisesASuccessNotice_RatherThanRenderingAnInPageBanner()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(new AppSettingsSaveResult(true));

        var page = Render<AppSettingsPage>();

        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        _flash.Received(1).Show("App settings saved.", FlashType.Success);
        Assert.Empty(page.FindAll(".kh-alert--warning"));
    }

    /// <summary>A save that throws (the settings file could not be written) used to leave Save
    /// disabled as "Saving…" until the page was opened again, with nothing said.</summary>
    [Fact]
    public async Task AFailedSave_RaisesAWarningNotice_AndSaveCanBePressedAgain()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(_ => FailingSaveAsync());
        var page = Render<AppSettingsPage>();

        // Whether a failure escapes the click is asserted below, after what the host sees.
        var escaped = await Record.ExceptionAsync(() => page.InvokeAsync(() => page.Find(SaveButton).ClickAsync(new())));

        var save = page.Find(SaveButton);
        Assert.False(save.HasAttribute("disabled"));
        Assert.Equal("Save", save.TextContent.Trim());
        _flash.Received(1).Show("App settings could not be saved.", FlashType.Warning);
        Assert.Null(escaped);
    }

    /// <summary>A failure thrown out of the handler can end the console's circuit. bUnit swallows a
    /// handler's exception once it has yielded, so the click above cannot see one escape: the handler
    /// is run directly, the one reason to reach a private handler by reflection.</summary>
    [Fact]
    public async Task AFailedSave_DoesNotEscapeTheHandler()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(_ => FailingSaveAsync());
        var page = Render<AppSettingsPage>();
        var handler = typeof(AppSettingsPage).GetMethod("SaveAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        Task save = Task.CompletedTask;
        await page.InvokeAsync(() => { save = (Task)handler.Invoke(page.Instance, [])!; });

        Assert.Null(await Record.ExceptionAsync(() => save.WaitAsync(TimeSpan.FromSeconds(5))));
    }

    [Fact]
    public async Task ARefusedSave_RaisesAWarningNotice_RatherThanRenderingAnInPageBanner()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>())
            .Returns(new AppSettingsSaveResult(false, "No admin user has a password yet"));

        var page = Render<AppSettingsPage>();

        await page.Find(".kh-app-settings__actions button").ClickAsync(new());

        _flash.Received(1).Show("No admin user has a password yet", FlashType.Warning);
        // Every kh-alert--warning left on the page is the persistent restart notice, never the
        // refusal reason: that must not print twice, once as a notice and once in the flow.
        Assert.DoesNotContain(
            page.FindAll(".kh-alert--warning"),
            el => el.TextContent.Contains("No admin user"));
    }

    /// <summary>The settings file could not be written: thrown once the save has yielded, as a
    /// real write fails.</summary>
    private static async Task<AppSettingsSaveResult> FailingSaveAsync()
    {
        await Task.Yield();
        throw new IOException("Disk full");
    }
}
