using Bunit;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>App Settings → Hosting Dashboard → "Click outside a dialog to close it": off by default.</summary>
/// <remarks>The click is matched in shortcuts.js, as Esc is: on a scrim marked
/// <c>data-kh-outside-close</c> it clicks that dialog's <c>[data-kh-escape]</c> target. These pin the
/// two things the script relies on: which dialogs carry the mark, and that the target is theirs.</remarks>
public class DialogOutsideClickTests : BunitContext
{
    private const string MarkedScrim = ".kh-scrim[data-kh-outside-close]";

    // What shortcuts.js looks for inside the scrim it was clicked on.
    private const string EscapeTargetOfAMarkedScrim = MarkedScrim + " > .kh-dialog > [data-kh-escape]";

    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private AppSettings _stored = new();

    public DialogOutsideClickTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _settings.Current.Returns(_ => _stored with { });
        Services.AddSingleton(_settings);
    }

    [Fact]
    public void Setting_IsOffByDefault()
        => Assert.False(new AppSettings().CloseDialogsOnOutsideClick);

    [Fact]
    public void WithTheSettingOff_NoDialogIsMarked()
    {
        var dialog = Render<Dialog>(p => p.Add(d => d.IsOpen, true));

        Assert.NotEmpty(dialog.FindAll(".kh-scrim"));
        Assert.Empty(dialog.FindAll(MarkedScrim));
    }

    [Fact]
    public void WithTheSettingOn_TheDialogIsMarked_AndItsEscapeTargetIsWhereTheScriptLooks()
    {
        _stored = new AppSettings { CloseDialogsOnOutsideClick = true };

        var dialog = Render<Dialog>(p => p.Add(d => d.IsOpen, true));

        Assert.Single(dialog.FindAll(EscapeTargetOfAMarkedScrim));
    }

    /// <summary>The script clicks the Esc target, so a click outside closes exactly as Esc does.</summary>
    [Fact]
    public void TheTargetAClickOutsideUses_ClosesAPlainDialog()
    {
        _stored = new AppSettings { CloseDialogsOnOutsideClick = true };
        var closed = 0;
        var dialog = Render<Dialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed++));

        dialog.Find(EscapeTargetOfAMarkedScrim).Click();

        Assert.Equal(1, closed);
    }

    /// <summary>An edit dialog's Esc asks before dropping changes; a click outside must ask the same way.</summary>
    [Fact]
    public void TheTargetAClickOutsideUses_RunsADialogsOwnEscapeInsteadOfClosing()
    {
        _stored = new AppSettings { CloseDialogsOnOutsideClick = true };
        var (closed, escaped) = (0, 0);
        var dialog = Render<Dialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.OnClose, () => closed++)
            .Add(d => d.OnEscape, () => escaped++));

        dialog.Find(EscapeTargetOfAMarkedScrim).Click();

        Assert.Equal(1, escaped);
        Assert.Equal(0, closed);
    }

    [Fact]
    public void ADialogEscCannotClose_IsNotMarked()
    {
        _stored = new AppSettings { CloseDialogsOnOutsideClick = true };

        var dialog = Render<Dialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.CloseOnEscape, false));

        Assert.Empty(dialog.FindAll(MarkedScrim));
    }

    /// <summary>The setting is read as a dialog is drawn: saved while one is open, it applies from the next draw.</summary>
    [Fact]
    public void TurnedOnAfterADialogOpened_MarksItWhenItIsNextDrawn()
    {
        var dialog = Render<Dialog>(p => p.Add(d => d.IsOpen, true));
        Assert.Empty(dialog.FindAll(MarkedScrim));

        _stored = new AppSettings { CloseDialogsOnOutsideClick = true };
        dialog.Render();

        Assert.Single(dialog.FindAll(MarkedScrim));
    }

    /// <summary>A dialog drawn where no settings service exists (a bare test host) still opens, unmarked.</summary>
    [Fact]
    public void WithoutASettingsService_TheDialogStillRenders_Unmarked()
    {
        using var bare = new BunitContext();
        bare.JSInterop.Mode = JSRuntimeMode.Loose;

        var dialog = bare.Render<Dialog>(p => p.Add(d => d.IsOpen, true));

        Assert.NotEmpty(dialog.FindAll(".kh-dialog"));
        Assert.Empty(dialog.FindAll(MarkedScrim));
    }
}
