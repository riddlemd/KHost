using Bunit;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The page edits a copy and writes only on Save; navigating away used to drop changes.</summary>
public class AppSettingsPageGuardTests : BunitContext
{
    private const string Elsewhere = "http://localhost/settings/media-manager";

    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly IDialogService _dialog = Substitute.For<IDialogService>();
    private readonly AppSettings _stored = new();

    public AppSettingsPageGuardTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialog);

        Services.AddNewVenuesSection();

        _settings.Current.Returns(_ => _stored with { });
        _settings.DefaultMediaDirectory.Returns("/karaoke");
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(new AppSettingsSaveResult(true));

        Services.AddSingleton(_settings);
        Services.AddFFmpegSection();
        Services.AddBreakMusicSection();
    }

    [Fact]
    public async Task Leaving_WithNoEdits_AsksNothing()
    {
        var page = Render<AppSettingsPage>();

        await NavigateAsync(page);

        Assert.Equal(Elsewhere, Navigation.Uri);
        await _dialog.DidNotReceive().ShowUnsavedChangesAsync(
            Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<string?>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task Leaving_WithEdits_HoldsTheNavigationAndAsks()
    {
        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);

        await NavigateAsync(page);

        // Held, not cancelled: the host has not answered yet, and the page must still be here
        // for them to answer on.
        Assert.DoesNotContain("media-manager", Navigation.Uri);
        await _dialog.Received(1).ShowUnsavedChangesAsync(
            Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<string?>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task Saving_WritesTheChangesAndThenLeaves()
    {
        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);
        await NavigateAsync(page);

        await AnswerAsync(page, save: true);

        await _settings.Received(1).SaveAsync(Arg.Is<AppSettings>(s => s.LeadInGraceSeconds == 5));
        Assert.Equal(Elsewhere, Navigation.Uri);
    }

    [Fact]
    public async Task Discarding_LeavesWithoutWriting()
    {
        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);
        await NavigateAsync(page);

        await AnswerAsync(page, save: false);

        await _settings.DidNotReceive().SaveAsync(Arg.Any<AppSettings>());
        Assert.Equal(Elsewhere, Navigation.Uri);
    }

    [Fact]
    public async Task Discarding_DoesNotAskAgainOnTheWayOut()
    {
        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);
        await NavigateAsync(page);

        await AnswerAsync(page, save: false);

        // The edits are still on the model, so without a bypass the guard would catch the very
        // navigation the host just asked for and the page would never let go.
        await _dialog.Received(1).ShowUnsavedChangesAsync(
            Arg.Any<Func<Task>>(), Arg.Any<Func<Task>>(), Arg.Any<string?>(), Arg.Any<Action?>());
    }

    [Fact]
    public async Task ARefusedSave_KeepsTheHostOnThePage()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>())
            .Returns(new AppSettingsSaveResult(false, "No admin user has a password yet"));

        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);
        await NavigateAsync(page);

        await AnswerAsync(page, save: true);

        // Carrying them away would hide the reason the settings did not take.
        Assert.DoesNotContain("media-manager", Navigation.Uri);
    }

    [Fact]
    public async Task AFailedSave_KeepsTheHostOnThePage()
    {
        _settings.SaveAsync(Arg.Any<AppSettings>()).Returns(_ => FailingSaveAsync());
        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);

        await NavigateAsync(page);
        await Record.ExceptionAsync(() => AnswerAsync(page, save: true));

        // The edits did not take: leaving would drop them with no way back.
        Assert.DoesNotContain("media-manager", Navigation.Uri);
    }

    [Fact]
    public async Task EditingBackToWhatIsStored_IsNotAChange()
    {
        var page = Render<AppSettingsPage>();
        Edit(page, leadInGraceSeconds: 5);
        Edit(page, leadInGraceSeconds: _stored.LeadInGraceSeconds);

        await NavigateAsync(page);

        // Comparing against what is stored, rather than tracking that a field was touched.
        Assert.Equal(Elsewhere, Navigation.Uri);
    }

    /// <summary>Save sits at the foot of a long page, so an edit says so beside it.</summary>
    [Fact]
    public void AnEdit_IsMarkedUnsavedBesideSave()
    {
        var page = Render<AppSettingsPage>();
        Assert.Empty(page.FindAll(".kh-app-settings__unsaved"));

        Edit(page, leadInGraceSeconds: 5);

        Assert.Single(page.FindAll(".kh-app-settings__unsaved"));
    }

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    /// <summary>Navigates on the renderer's own thread, as a link click in the app would.</summary>
    private Task NavigateAsync(IRenderedComponent<AppSettingsPage> page)
        => page.InvokeAsync(() => Navigation.NavigateTo(Elsewhere));

    /// <summary>Runs the answer the dialog was handed, as the host clicking that button would.</summary>
    private Task AnswerAsync(IRenderedComponent<AppSettingsPage> page, bool save)
    {
        var call = _dialog.ReceivedCalls().Last(c =>
            c.GetMethodInfo().Name == nameof(IDialogService.ShowUnsavedChangesAsync));

        var handler = (Func<Task>)call.GetArguments()[save ? 0 : 1]!;

        return page.InvokeAsync(handler);
    }

    private static void Edit(IRenderedComponent<AppSettingsPage> page, int leadInGraceSeconds)
        => page.Find("select#lead-in-grace").Change(leadInGraceSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The settings file could not be written: thrown once the save has yielded, as a
    /// real write fails.</summary>
    private static async Task<AppSettingsSaveResult> FailingSaveAsync()
    {
        await Task.Yield();
        throw new IOException("Disk full");
    }
}
