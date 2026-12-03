using Bunit;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The settings menu's theme list: one alphabetical list, whatever each theme's source.</summary>
public class ThemeFlyoutTests : BunitContext
{
    private readonly IThemeService _themes = Substitute.For<IThemeService>();

    public ThemeFlyoutTests()
    {
        this.AddKHostTestDefaults();

        // Built-ins first, then a plugin's, then a custom theme: the service's own order.
        _themes.AvailableThemes.Returns(["inkwell", "grape", "football-chicago-bears", "custom-1"]);
        _themes.CurrentTheme.Returns("inkwell");
        _themes.DisplayNameFor("inkwell").Returns("Inkwell");
        _themes.DisplayNameFor("grape").Returns("Grape");
        _themes.DisplayNameFor("football-chicago-bears").Returns("Chicago Bears");
        _themes.DisplayNameFor("custom-1").Returns("aqua night");

        Services.AddSingleton(_themes);
    }

    [Fact]
    public void Themes_AreListedAlphabeticallyByName_IgnoringCase()
    {
        var cut = Render<ThemeFlyout>();

        var names = cut.FindAll("button.kh-dropdown__item").Select(b => b.TextContent.Trim());

        Assert.Equal(["aqua night", "Chicago Bears", "Grape", "Inkwell"], names);
    }

    [Fact]
    public async Task Choosing_AThemeAfterSorting_SetsThatTheme()
    {
        var cut = Render<ThemeFlyout>();

        await cut.InvokeAsync(() => cut.FindAll("button.kh-dropdown__item")[1].Click());

        await _themes.Received(1).SetThemeAsync("football-chicago-bears");
    }
}
