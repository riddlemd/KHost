using Bunit;
using KHost.UserInterface.Components;
using Microsoft.AspNetCore.Components;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>Rendering the menu only while open revives the dead chevron; assert markup, not CSS.</summary>
public class SplitButtonTests : BunitContext
{
    private const string MenuSelector = ".kh-split-btn__menu";
    private const string ToggleSelector = ".kh-split-btn__toggle";
    private const string PrimarySelector = ".kh-split-btn__primary";

    private readonly BunitJSModuleInterop _menuScript;

    public SplitButtonTests()
    {
        // The component imports its positioning module when its menu first opens.
        JSInterop.Mode = JSRuntimeMode.Loose;
        _menuScript = JSInterop.SetupModule("/js/dropdown-menu.js");
        _menuScript.Mode = JSRuntimeMode.Loose;
    }

    private int MenuScriptImports()
        => JSInterop.Invocations.Count(i => i.Identifier == "import" && Equals(i.Arguments.FirstOrDefault(), "/js/dropdown-menu.js"));

    /// <summary>A results table draws one per row: a closed menu loads nothing.</summary>
    [Fact]
    public void AClosedMenu_LoadsNoMenuScript()
    {
        RenderWith(Items("Edit"));

        Assert.Equal(0, MenuScriptImports());
    }

    [Fact]
    public void OpeningTheMenu_LoadsTheMenuScriptOnce_AndPlacesTheMenuEachTime()
    {
        var button = RenderWith(Items("Edit", "Delete"));

        button.Find(ToggleSelector).Click();
        button.Find(ToggleSelector).Click();
        button.Find(ToggleSelector).Click();

        Assert.Equal(1, MenuScriptImports());
        Assert.Equal(2, _menuScript.Invocations.Count(i => i.Identifier == "positionMenu"));
    }

    private IRenderedComponent<SplitButton> RenderWith(RenderFragment? buttons)
        => Render<SplitButton>(parameters => parameters
            .Add(p => p.Text, builder => builder.AddContent(0, "Enqueue"))
            .Add(p => p.Buttons, buttons));

    private static RenderFragment Items(params string[] labels) => builder =>
    {
        foreach (var label in labels)
        {
            builder.OpenElement(0, "button");
            builder.AddContent(1, label);
            builder.CloseElement();
        }
    };

    [Fact]
    public void TheMenu_IsInTheDocumentWhileClosed_SoTheToggleCanTellWhetherItHoldsAnything()
    {
        var button = RenderWith(Items("Edit"));

        var menu = button.Find(MenuSelector);

        Assert.True(menu.HasAttribute("hidden"));
        Assert.Single(button.FindAll($"{MenuSelector} button"));
    }

    /// <summary>What "no options" looks like to the CSS: the menu is there, with nothing in it.</summary>
    [Fact]
    public void AMenuWhoseCallerSuppliedNothing_HoldsNoButtons()
    {
        var button = RenderWith(Items());

        Assert.NotNull(button.Find(MenuSelector));
        Assert.Empty(button.FindAll($"{MenuSelector} button"));
    }

    /// <summary>An empty list and no fragment at all must look the same.</summary>
    [Fact]
    public void AMenuWithNoFragmentAtAll_HoldsNoButtons()
    {
        var button = RenderWith(buttons: null);

        Assert.NotNull(button.Find(MenuSelector));
        Assert.Empty(button.FindAll($"{MenuSelector} button"));
    }

    [Fact]
    public void TheToggle_Opens_AndClosesTheMenuAgain()
    {
        var button = RenderWith(Items("Edit", "Delete"));

        button.Find(ToggleSelector).Click();
        Assert.False(button.Find(MenuSelector).HasAttribute("hidden"));

        button.Find(ToggleSelector).Click();
        Assert.True(button.Find(MenuSelector).HasAttribute("hidden"));
    }

    /// <summary>The overlay closes the menu on an outside click; a permanent one eats page clicks.</summary>
    [Fact]
    public void TheClickAwayOverlay_ExistsOnlyWhileOpen()
    {
        var button = RenderWith(Items("Edit"));

        Assert.Empty(button.FindAll(".kh-split-btn__overlay"));

        button.Find(ToggleSelector).Click();

        Assert.Single(button.FindAll(".kh-split-btn__overlay"));
    }

    /// <summary>The menu holding a caller's items must not stop the button being a button.</summary>
    [Fact]
    public void ThePrimaryHalf_StillRaisesOnClick()
    {
        var clicks = 0;
        var button = Render<SplitButton>(parameters => parameters
            .Add(p => p.Text, builder => builder.AddContent(0, "Enqueue"))
            .Add(p => p.Buttons, Items("Edit"))
            .Add(p => p.OnClick, () => clicks++));

        button.Find(PrimarySelector).Click();

        Assert.Equal(1, clicks);
    }

    [Fact]
    public void Disabled_TakesBothHalvesWithIt()
    {
        var button = Render<SplitButton>(parameters => parameters
            .Add(p => p.Text, builder => builder.AddContent(0, "Enqueue"))
            .Add(p => p.Buttons, Items("Edit"))
            .Add(p => p.Disabled, true));

        Assert.True(button.Find(PrimarySelector).HasAttribute("disabled"));
        Assert.True(button.Find(ToggleSelector).HasAttribute("disabled"));
    }

    /// <summary>The reason PrimaryDisabled exists: a row whose main action cannot apply, but whose
    /// menu still offers something worth reaching.</summary>
    [Fact]
    public void PrimaryDisabled_LeavesTheToggleReachable()
    {
        var button = Render<SplitButton>(parameters => parameters
            .Add(p => p.Text, builder => builder.AddContent(0, "Enqueue"))
            .Add(p => p.Buttons, Items("Edit"))
            .Add(p => p.PrimaryDisabled, true));

        Assert.True(button.Find(PrimarySelector).HasAttribute("disabled"));
        Assert.False(button.Find(ToggleSelector).HasAttribute("disabled"));
    }

    // Esc closes an open menu: shortcuts.js clicks the open menu's [data-kh-menu-escape] target and
    // lets a focused toggle saying aria-expanded="true" through (console-escape.test.js).
    [Fact]
    public void Open_TheOverlayIsTheEscTarget_AndTheToggleSaysTrue()
    {
        var button = RenderWith(Items("Edit"));

        button.Find(ToggleSelector).Click();

        Assert.True(Assert.Single(button.FindAll("[data-kh-menu-escape]")).ClassList.Contains("kh-split-btn__overlay"));
        Assert.Equal("true", button.Find(ToggleSelector).GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Closed_HasNoEscTarget_AndTheToggleSaysFalse()
    {
        var button = RenderWith(Items("Edit"));

        Assert.Empty(button.FindAll("[data-kh-menu-escape]"));
        Assert.Equal("false", button.Find(ToggleSelector).GetAttribute("aria-expanded"));
    }
}
