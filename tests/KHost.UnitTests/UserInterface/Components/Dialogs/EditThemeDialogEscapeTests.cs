using Bunit;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc in Edit Theme: only Name and Enabled are Input* components, yet every picker and
/// value box must ask before its edit is thrown away.</summary>
public class EditThemeDialogEscapeTests : BunitContext
{
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private int _closed;

    public EditThemeDialogEscapeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(Substitute.For<IThemeService>());
        Services.AddSingleton(_dialogs);
    }

    [Fact]
    public void Escape_WithNothingChanged_Closes()
    {
        var cut = Render();

        cut.Find("[data-kh-escape]").Click();

        _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Escape_AfterTheNameChangeReachedDotNet_Asks()
    {
        var cut = Render();
        cut.Find("#theme-name").Change("Mine");

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAColourPick_Asks()
    {
        var field = ThemeVariableCatalog.Fields.First(f => f.Kind == ThemeVariableKind.Color);
        var cut = Render();
        cut.Find($"input[aria-label='{field.Label} colour picker']").Change("#ff0000");

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterAVariableTypedAndCommitted_Asks()
    {
        var field = ThemeVariableCatalog.Fields.First(f => f.Kind == ThemeVariableKind.Text);
        var cut = Render();
        cut.Find($"#theme-field-{field.Key.TrimStart('-')}").Change("rgba(1, 2, 3, 0.5)");

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    private void AssertAsked()
    {
        _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(0, _closed);
    }

    private IRenderedComponent<EditThemeDialog> Render()
        => Render<EditThemeDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.OnClose, () => _closed++));
}
