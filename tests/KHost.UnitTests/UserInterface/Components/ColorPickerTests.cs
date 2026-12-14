using Bunit;
using KHost.UserInterface.Components;

namespace KHost.UnitTests.UserInterface.Components;

public class ColorPickerTests : BunitContext
{
    private string? _changedTo = "unchanged";

    private IRenderedComponent<ColorPicker> Picker(string? value, bool clearable = true)
        => Render<ColorPicker>(ps => ps
            .Add(p => p.Id, "color")
            .Add(p => p.Value, value)
            .Add(p => p.Fallback, "#123456")
            .Add(p => p.Clearable, clearable)
            .Add(p => p.ValueChanged, (string? v) => _changedTo = v));

    [Fact]
    public void NoColor_ShowsTheFallbackWithNothingToClear()
    {
        var cut = Picker(null);

        Assert.Equal("#123456", cut.Find("#color").GetAttribute("value"));
        Assert.Empty(cut.FindAll("#color-clear"));
    }

    [Fact]
    public void AColor_ShowsItWithAClearButton()
    {
        var cut = Picker("#abcdef");

        Assert.Equal("#abcdef", cut.Find("#color").GetAttribute("value"));
        Assert.Single(cut.FindAll("#color-clear"));
    }

    [Fact]
    public void Clearing_HandsBackNoColor()
    {
        Picker("#abcdef").Find("#color-clear").Click();

        Assert.Null(_changedTo);
    }

    [Fact]
    public void Picking_HandsBackThePickedColor()
    {
        Picker(null).Find("#color").Change("#00ff00");

        Assert.Equal("#00ff00", _changedTo);
    }

    /// <summary>A box that must always hold a color offers no way to empty it.</summary>
    [Fact]
    public void NotClearable_AColor_HasNoClearButton()
        => Assert.Empty(Picker("#abcdef", clearable: false).FindAll("#color-clear"));
}
