using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A dialog that throws is said in an error dialog; the console carries on.</summary>
public class DialogHostErrorTests : BunitContext
{
    private readonly DialogService _dialogs = new(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());

    public DialogHostErrorTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs);

        var themes = Substitute.For<IThemeService>();
        themes.ReadVariablesAsync(Arg.Any<string>()).Returns(ThemeVariableCatalog.Defaults());
        Services.AddSingleton(themes);
    }

    [Fact]
    public async Task AFailingSave_ShowsTheErrorInPlaceOfTheDialog()
    {
        var host = Render<DialogHost>();
        var cancelled = 0;

        await _dialogs.RequestEditAsync(
            new ThemeDefinition { Id = "t1", Name = "Neon" },
            onSave: _ => throw new InvalidOperationException("database is locked"),
            onCancel: () => cancelled++);

        await host.Find(".kh-theme-edit-dialog__save-btn").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Single(host.FindAll(".kh-error-dialog")));
        Assert.Empty(host.FindAll(".kh-theme-edit-dialog"));
        // A caller awaiting the dialog's answer hears it end, as from the header's X.
        Assert.Equal(1, cancelled);
    }
}
