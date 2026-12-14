using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Interactions.Requests;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A dialog's own SaveAsync closing itself after OnSave fires DialogHost's OnClose too,
/// which invokes onCancel on top of the save that already succeeded.</summary>
public class DialogHostSaveTests : BunitContext
{
    private readonly DialogService _dialogService = new(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());

    public DialogHostSaveTests()
    {
        this.AddKHostTestDefaults();

        var themeService = Substitute.For<IThemeService>();
        // Every catalog field fails validation without a usable value; only the real defaults pass.
        themeService.ReadVariablesAsync(Arg.Any<string>()).Returns(ThemeVariableCatalog.Defaults());

        Services.AddSingleton<IDialogService>(_dialogService);
        Services.AddSingleton(themeService);

        // [Inject] is resolved for real here (unlike the reflection-built dialog tests), so every
        // nullable dependency EditUserDialog declares still needs a registration or DI throws.
        var userGroupsService = Substitute.For<IUserGroupsService>();
        // NSubstitute hands back a completed task wrapping null for an unstubbed Task<T> return.
        userGroupsService.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PaginatedResult<KHostUserGroup>());
        Services.AddSingleton(userGroupsService);
        Services.AddSingleton(Substitute.For<IPerformanceService>());
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(Substitute.For<ITipsService>());

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());
        Services.AddSingleton(appSettings);
    }

    [Fact]
    public async Task SavingThroughTheDialogHost_CompletesAsSavedAndNeverInvokesCancel()
    {
        var host = Render<DialogHost>();

        ThemeDefinition? saved = null;
        var cancelled = false;

        await _dialogService.RequestEditAsync(
            new ThemeDefinition { Id = "t1", Name = "Neon" },
            onSave: theme => { saved = theme; return Task.CompletedTask; },
            onCancel: () => cancelled = true);

        host.Find(".kh-theme-edit-dialog__save-btn").Click();

        host.WaitForAssertion(() => Assert.NotNull(saved));

        Assert.Equal("Neon", saved!.Name);
        Assert.False(cancelled);
    }

    /// <summary>The dialog's own CancelAsync used to invoke OnClose itself before also calling
    /// CloseAsync, which invoked it again; DialogHost's onCancel fired twice for one click.</summary>
    [Fact]
    public async Task CancelThroughTheDialogHost_InvokesOnCancelOnce_Theme()
    {
        var host = Render<DialogHost>();
        var cancelCount = 0;

        await _dialogService.RequestEditAsync(
            (ThemeDefinition?)null,
            onSave: _ => Task.CompletedTask,
            onCancel: () => cancelCount++);

        host.Find(".kh-theme-edit-dialog__cancel-btn").Click();

        host.WaitForAssertion(() => Assert.Equal(1, cancelCount));
    }

    [Fact]
    public async Task CancelThroughTheDialogHost_InvokesOnCancelOnce_User()
    {
        var host = Render<DialogHost>();
        var cancelCount = 0;

        await _dialogService.RequestEditAsync(
            (KHostUser?)null,
            onSave: _ => Task.CompletedTask,
            onCancel: () => cancelCount++);

        host.Find(".kh-user-edit-dialog__cancel-btn").Click();

        host.WaitForAssertion(() => Assert.Equal(1, cancelCount));
    }

    [Fact]
    public async Task CancelThroughTheDialogHost_InvokesOnCancelOnce_UserGroup()
    {
        var host = Render<DialogHost>();
        var cancelCount = 0;

        await _dialogService.RequestEditAsync(
            (KHostUserGroup?)null,
            onSave: _ => Task.CompletedTask,
            onCancel: () => cancelCount++);

        host.Find(".kh-user-group-edit-dialog__cancel-btn").Click();

        host.WaitForAssertion(() => Assert.Equal(1, cancelCount));
    }

    [Fact]
    public async Task ConfirmingThroughTheDialogHost_ClosesItAndNeverInvokesCancel()
    {
        var host = Render<DialogHost>();
        var confirms = 0;
        var cancels = 0;

        await _dialogService.ShowConfirmationAsync("Sure?", () => { confirms++; return Task.CompletedTask; }, onCancel: () => cancels++);
        await host.Find(".kh-confirmation-dialog__confirm-btn").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-confirmation-dialog")));
        Assert.Equal(1, confirms);
        Assert.Equal(0, cancels);
    }

    [Fact]
    public async Task CancellingAConfirmationThroughTheDialogHost_InvokesOnCancelOnce()
    {
        var host = Render<DialogHost>();
        var cancels = 0;

        await _dialogService.ShowConfirmationAsync("Sure?", () => Task.CompletedTask, onCancel: () => cancels++);
        await host.Find(".kh-confirmation-dialog__cancel-btn").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-confirmation-dialog")));
        Assert.Equal(1, cancels);
    }

    [Fact]
    public async Task SubmittingAPromptThroughTheDialogHost_ClosesItAndNeverInvokesCancel()
    {
        var host = Render<DialogHost>();
        IReadOnlyDictionary<string, string>? submitted = null;
        var cancels = 0;

        await _dialogService.RequestTextPromptAsync(
            "Sign in", null, [new TextPromptField("login", "Login")],
            onSubmit: values => { submitted = values; return Task.CompletedTask; },
            onCancel: () => cancels++);
        host.Find("#kh-text-prompt-dialog-login").Input("host@example.com");
        await host.Find(".kh-text-prompt-dialog__submit-btn").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-text-prompt-dialog")));
        Assert.Equal("host@example.com", submitted?["login"]);
        Assert.Equal(0, cancels);
    }

    [Fact]
    public async Task DismissingAnError_TellsTheCaller_AndTryingAgainDoesNot()
    {
        var host = Render<DialogHost>();
        var closes = 0;
        var retries = 0;
        var error = new KHostException("The file went away.", "Check the drive.", "KH-TEST");

        await _dialogService.ShowErrorAsync(error, onRetry: () => retries++, onClose: () => closes++);
        await host.FindAll(".kh-error-dialog .kh-dialog__footer button").Single(b => b.TextContent == "Try again").ClickAsync(new());
        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-error-dialog")));
        Assert.Equal((1, 0), (retries, closes));

        await _dialogService.ShowErrorAsync(error, onRetry: () => retries++, onClose: () => closes++);
        await host.FindAll(".kh-error-dialog .kh-dialog__footer button").Single(b => b.TextContent == "Dismiss").ClickAsync(new());
        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-error-dialog")));
        Assert.Equal((1, 1), (retries, closes));
    }
    /// <summary>A second click lands while the first answer is still being carried out: the caller
    /// hears one answer (one delete, one tip), never two.</summary>
    [Fact]
    public async Task Confirm_PressedAgainWhileTheFirstRuns_ConfirmsOnce()
    {
        var host = Render<DialogHost>();
        var confirms = 0;
        var hold = new TaskCompletionSource();

        await _dialogService.ShowConfirmationAsync("Remove Ada?", async () => { confirms++; await hold.Task; });
        var button = host.Find(".kh-confirmation-dialog__confirm-btn");

        var first = button.ClickAsync(new());
        var second = button.ClickAsync(new());
        hold.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-confirmation-dialog")));
        Assert.Equal(1, confirms);
    }

    [Fact]
    public async Task Submit_PressedAgainWhileTheFirstRuns_SubmitsOnce()
    {
        var host = Render<DialogHost>();
        var submits = 0;
        var hold = new TaskCompletionSource();

        await _dialogService.RequestTextPromptAsync(
            "Sign in", null, [new TextPromptField("login", "Login")],
            onSubmit: async _ => { submits++; await hold.Task; });
        host.Find("#kh-text-prompt-dialog-login").Input("host@example.com");
        var button = host.Find(".kh-text-prompt-dialog__submit-btn");

        var first = button.ClickAsync(new());
        var second = button.ClickAsync(new());
        hold.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-text-prompt-dialog")));
        Assert.Equal(1, submits);
    }

    /// <summary>A save the store refused leaves the dialog open on what was typed; Save then tries
    /// again rather than being taken for an answer already given.</summary>
    [Fact]
    public async Task ARefusedSave_CanBeTriedAgain()
    {
        var host = Render<DialogHost>();
        var saves = 0;

        await _dialogService.RequestEditAsync(
            new KHostUserGroup { Id = Guid.NewGuid(), Name = "Staff" },
            onSave: _ => ++saves == 1
                ? throw new KHostException("That name is taken.", "Pick another.", "KH-TEST")
                : Task.CompletedTask);

        await host.Find(".kh-user-group-edit-dialog__save-btn").ClickAsync(new());
        Assert.Single(host.FindAll(".kh-user-group-edit-dialog"));

        await host.Find(".kh-user-group-edit-dialog__save-btn").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-user-group-edit-dialog")));
        Assert.Equal(2, saves);
    }
}
