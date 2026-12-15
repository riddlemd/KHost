using Bunit;
using KHost.UserInterface.Components;
using Microsoft.AspNetCore.Components;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>Esc closes an open menu: shortcuts.js clicks the open menu's [data-kh-menu-escape]
/// target, and treats its <c>.kh-dropdown__trigger</c> (aria-expanded while open) as a menu that
/// leaves Esc to the script (console-escape.test.js holds the script's side). This pins the markup
/// the script reads.</summary>
public class DropdownMenuEscapeTests : BunitContext
{
    private const string EscapeTarget = "[data-kh-menu-escape]";

    public DropdownMenuEscapeTests() => this.AddKHostTestDefaults();

    private IRenderedComponent<DropdownMenu> RenderMenu(Action<bool>? openChanged = null)
        => Render<DropdownMenu>(p => p
            .Add(m => m.Trigger, (RenderFragment)(b => b.AddContent(0, "Menu")))
            .Add(m => m.Items, (RenderFragment)(b => b.AddMarkupContent(0, "<button class=\"kh-dropdown__item\">One</button>")))
            .Add(m => m.OpenChanged, openChanged ?? (_ => { })));

    [Fact]
    public void Closed_HasNoEscapeTarget()
    {
        Assert.Empty(RenderMenu().FindAll(EscapeTarget));
    }

    [Fact]
    public void Open_TheEscapeTargetIsTheOverlay_AndTheTriggerSaysSo()
    {
        var cut = RenderMenu();

        cut.Find(".kh-dropdown__trigger").Click();

        Assert.True(Assert.Single(cut.FindAll(EscapeTarget)).ClassList.Contains("kh-dropdown__overlay"));
        Assert.Equal("true", cut.Find(".kh-dropdown__trigger").GetAttribute("aria-expanded"));
    }

    [Fact]
    public void ClickingTheEscapeTarget_ClosesTheMenu()
    {
        var changes = new List<bool>();
        var cut = RenderMenu(changes.Add);
        cut.Find(".kh-dropdown__trigger").Click();

        cut.Find(EscapeTarget).Click();

        Assert.Empty(cut.FindAll(".kh-dropdown__menu"));
        Assert.Empty(cut.FindAll(EscapeTarget));
        Assert.Equal([true, false], changes);
    }
}
