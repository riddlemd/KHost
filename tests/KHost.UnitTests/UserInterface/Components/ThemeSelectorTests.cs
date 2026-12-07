using Bunit;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The setup wizard's theme menu lists the themes as the settings menu does: alphabetical
/// by the name shown, whatever each theme's source.</summary>
public class ThemeSelectorTests : BunitContext
{
    private readonly IThemeService _themes = Substitute.For<IThemeService>();

    public ThemeSelectorTests()
    {
        this.AddKHostTestDefaults();

        _themes.AvailableThemes.Returns(["inkwell", "grape", "football-chicago-bears", "custom-1"]);
        _themes.CurrentTheme.Returns("inkwell");
        _themes.DisplayNameFor("inkwell").Returns("Inkwell");
        _themes.DisplayNameFor("grape").Returns("Grape");
        _themes.DisplayNameFor("football-chicago-bears").Returns("Chicago Bears");
        _themes.DisplayNameFor("custom-1").Returns("aqua night");

        Services.AddSingleton(_themes);
    }

    [Fact]
    public void Themes_AreListedAlphabeticallyByName_WithTheCurrentOneTicked()
    {
        var cut = Render<ThemeSelector>();
        Assert.Equal("Inkwell", cut.Find(".kh-dropdown__trigger-label").TextContent.Trim());

        cut.Find(".kh-dropdown__trigger").Click();

        var items = cut.FindAll("button.kh-dropdown__item");
        Assert.Equal(["aqua night", "Chicago Bears", "Grape", "Inkwell"], items.Select(b => b.TextContent.Trim()));
        Assert.Contains("kh-dropdown__item--selected", items[3].ClassList);
    }

    [Fact]
    public async Task Choosing_AThemeAfterSorting_SetsThatTheme()
    {
        var cut = Render<ThemeSelector>();
        cut.Find(".kh-dropdown__trigger").Click();

        await cut.InvokeAsync(() => cut.FindAll("button.kh-dropdown__item")[1].Click());

        await _themes.Received(1).SetThemeAsync("football-chicago-bears");
    }
}
