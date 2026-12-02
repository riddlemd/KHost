using Bunit;
using KHost.UserInterface.Components.Layout;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Layout;

public class SetupLayoutTests : BunitContext
{
    private readonly DialogService _dialogs = new(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());

    public SetupLayoutTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs);

        Services.AddSingleton(Substitute.For<IThemeService>());
    }

    /// <summary>A wizard step whose save throws something it did not expect says so in a dialog
    /// rather than taking the wizard down to the error bar.</summary>
    [Fact]
    public async Task AStepThatThrows_ShowsTheErrorAndKeepsTheWizard()
    {
        var layout = Render<SetupLayout>(ps => ps.Add(l => l.Body, (RenderFragment)(builder =>
        {
            builder.OpenComponent<ThrowingStep>(0);
            builder.CloseComponent();
        })));

        await layout.Find(".throwing-step").ClickAsync(new());

        layout.WaitForAssertion(() => Assert.Single(layout.FindAll(".kh-error-dialog")));
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll(".throwing-step")));
    }

    private sealed class ThrowingStep : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "class", "throwing-step");
            builder.AddAttribute(2, "onclick", EventCallback.Factory.Create(this, () => throw new UnauthorizedAccessException("settings file is read-only")));
            builder.CloseElement();
        }
    }
}
