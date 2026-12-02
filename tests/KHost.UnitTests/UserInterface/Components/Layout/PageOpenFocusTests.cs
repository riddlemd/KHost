using Bunit;
using KHost.UserInterface.Components.Layout;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Layout;

/// <summary>Both layouts tell the page script when a page opens, so its first field takes the caret.</summary>
public class PageOpenFocusTests : BunitContext
{
    public PageOpenFocusTests()
    {
        JSInterop.SetupVoid("onPageOpen").SetVoidResult();
    }

    [Fact]
    public void OpeningAndEachNavigation_TellThePageScript()
    {
        Render<PageOpenFocus>();
        Assert.Single(JSInterop.VerifyInvoke("onPageOpen", 1));

        Services.GetRequiredService<NavigationManager>().NavigateTo("/settings");

        JSInterop.VerifyInvoke("onPageOpen", 2);
    }
}
