using KHost.UnitTests.Domain.Services.Visualisations;

namespace KHost.UnitTests.UserInterface;

/// <summary>shortcuts.js and sound-board.js call browser-keys.js's one "is the host typing?" rule without a
/// fallback, so both console pages must load browser-keys.js before shortcuts.js (sound-board.js is a module
/// imported long after either page has loaded).</summary>
public class ConsoleScriptOrderTests
{
    [Theory]
    [InlineData("wwwroot/native.html")]
    [InlineData("Components/App.razor")]
    public void BrowserKeys_LoadsBeforeShortcuts(string page)
    {
        var text = File.ReadAllText(Path.Combine(VisualiserPresetServiceTests.RepositoryRoot(), "src", "KHost.UserInterface", page));

        var browserKeys = text.IndexOf("js/browser-keys.js", StringComparison.Ordinal);
        var shortcuts = text.IndexOf("js/shortcuts.js", StringComparison.Ordinal);

        Assert.True(browserKeys >= 0, "browser-keys.js is not loaded");
        Assert.True(shortcuts > browserKeys, "shortcuts.js loads before browser-keys.js");
    }

    /// <summary>The settings search's script is called by name once its box renders, so both console
    /// pages (the window and a browser tab) must load it; the window's own page once did not.</summary>
    [Theory]
    [InlineData("wwwroot/native.html")]
    [InlineData("Components/App.razor")]
    public void SettingsSearch_IsLoaded(string page)
    {
        var text = File.ReadAllText(Path.Combine(VisualiserPresetServiceTests.RepositoryRoot(), "src", "KHost.UserInterface", page));

        Assert.Contains("<script src=\"js/settings-search.js\"></script>", text);
    }
}
