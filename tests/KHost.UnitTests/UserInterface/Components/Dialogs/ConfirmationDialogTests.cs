using Bunit;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A confirm answers from the keyboard: Cancel takes focus when it opens and Esc backs out.</summary>
public class ConfirmationDialogTests : BunitContext
{
    public ConfirmationDialogTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    [Fact]
    public void Opening_FocusesCancel()
    {
        var cut = Render<ConfirmationDialog>(p => p.Add(d => d.IsOpen, true));

        // focusFirstInput takes [autofocus] first, so this is the button that ends up focused.
        var focused = cut.FindAll("[autofocus]");
        Assert.Single(focused);
        Assert.Equal("Cancel", focused[0].TextContent.Trim());
        JSInterop.VerifyInvoke("focusFirstInput");
    }

    /// <summary>The header draws the icon the dialog was given (a warning triangle unless told
    /// otherwise), not a glyph named after the parameter.</summary>
    [Fact]
    public void TheHeader_DrawsTheWarningIcon()
    {
        var cut = Render<ConfirmationDialog>(p => p.Add(d => d.IsOpen, true));

        Assert.Single(cut.FindAll(".kh-dialog__header i.bi-exclamation-triangle-fill"));
        Assert.Empty(cut.FindAll(".kh-dialog__header i.bi-TitleIcon"));
    }

    [Fact]
    public void Escape_Cancels()
    {
        var cancelled = false;
        var confirmed = false;
        var cut = Render<ConfirmationDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.OnClose, () => cancelled = true)
            .Add(d => d.OnConfirm, () => confirmed = true));

        // shortcuts.js clicks the top dialog's escape target on Esc.
        cut.Find("[data-kh-escape]").Click();

        Assert.True(cancelled);
        Assert.False(confirmed);
    }

    /// <summary>Esc is matched in shortcuts.js, not here: the dialog carries no key handler, so
    /// typing in one never crosses the circuit.</summary>
    [Fact]
    public void ADialog_HasNoKeyHandler()
    {
        var cut = Render<Dialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.Body, (RenderFragment)(b => b.AddContent(0, "body"))));

        Assert.Throws<MissingEventHandlerException>(
            () => cut.Find(".kh-dialog").KeyDown(new KeyboardEventArgs { Key = "Escape" }));
    }

    /// <summary>Every dialog answers Esc by default, as its header X does.</summary>
    [Fact]
    public void ADialog_ByDefault_ClosesOnEscape()
    {
        var closed = false;
        var cut = Render<Dialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.OnClose, () => closed = true));

        cut.Find("[data-kh-escape]").Click();

        Assert.True(closed);
    }

    [Fact]
    public void ADialog_WithItsOwnEscape_RunsThatInsteadOfClosing()
    {
        var closed = false;
        var escaped = false;
        var cut = Render<Dialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.OnClose, () => closed = true)
            .Add(d => d.OnEscape, () => escaped = true));

        cut.Find("[data-kh-escape]").Click();

        Assert.True(escaped);
        Assert.False(closed);
    }
}
