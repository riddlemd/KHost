using Bunit;
using KHost.UserInterface.Components;
using Microsoft.AspNetCore.Components;

namespace KHost.UnitTests.UserInterface.Components;

public class HintTests : BunitContext
{
    private IRenderedComponent<Hint> RenderHint() => Render<Hint>(p => p
        .Add(h => h.Text, "Deleted when KHost closes.")
        .Add(h => h.ChildContent, (RenderFragment)(b => b.AddMarkupContent(0, "<span class=\"tag\">Ephemeral</span>"))));

    [Fact]
    public void Render_DrawsWhatItExplains_AndTheTextAsATooltipDescribingIt()
    {
        var cut = RenderHint();

        var hint = cut.Find(".kh-hint");
        var text = cut.Find(".kh-hint__text");
        Assert.NotNull(hint.QuerySelector(".tag"));
        Assert.Equal("Deleted when KHost closes.", text.TextContent);
        Assert.Equal("tooltip", text.GetAttribute("role"));
        Assert.Equal(text.Id, hint.GetAttribute("aria-describedby"));
        Assert.Equal("0", hint.GetAttribute("tabindex"));
    }

    /// <summary>A touchscreen has no hover, so a tap is what shows it.</summary>
    [Fact]
    public void Tap_OpensIt_AndASecondTapClosesIt()
    {
        var cut = RenderHint();

        cut.Find(".kh-hint").Click();
        Assert.Contains("kh-hint__text--open", cut.Find(".kh-hint__text").ClassList);

        cut.Find(".kh-hint").Click();
        Assert.DoesNotContain("kh-hint__text--open", cut.Find(".kh-hint__text").ClassList);
    }

    [Fact]
    public void LeavingIt_ClosesIt()
    {
        var cut = RenderHint();
        cut.Find(".kh-hint").Click();

        cut.Find(".kh-hint").FocusOut();

        Assert.DoesNotContain("kh-hint__text--open", cut.Find(".kh-hint__text").ClassList);
    }

    /// <summary>Two hints on one page must not describe each other.</summary>
    [Fact]
    public void TwoHints_HaveTheirOwnIds()
    {
        var first = RenderHint().Find(".kh-hint__text").Id;
        var second = RenderHint().Find(".kh-hint__text").Id;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ATitle_LeadsTheText()
    {
        var cut = Render<Hint>(p => p.Add(h => h.Title, "Singing").Add(h => h.Text, "While the words are on screen."));

        Assert.Equal("Singing", cut.Find(".kh-hint__text .kh-hint__title").TextContent);
        Assert.Equal("SingingWhile the words are on screen.", cut.Find(".kh-hint__text").TextContent);
    }

    /// <summary>Around a control that takes focus itself, the wrapper is no second tab stop.</summary>
    [Fact]
    public void AroundAControl_IsNoTabStopOfItsOwn()
    {
        var cut = Render<Hint>(p => p
            .Add(h => h.Text, "Shown while the words are on screen.")
            .Add(h => h.Focusable, false)
            .Add(h => h.ChildContent, (RenderFragment)(b => b.AddMarkupContent(0, "<input type=\"checkbox\" />"))));

        var hint = cut.Find(".kh-hint");
        Assert.False(hint.HasAttribute("tabindex"));
        Assert.Contains("kh-hint--around", hint.ClassList);
        Assert.Equal("tooltip", cut.Find(".kh-hint__text").GetAttribute("role"));
    }
}
