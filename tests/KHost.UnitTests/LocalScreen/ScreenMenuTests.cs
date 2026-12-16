using System.Runtime.InteropServices;
using KHost.LocalScreen;
using KHost.UnitTests.UserInterface;
using Riftway;

namespace KHost.UnitTests.LocalScreen;

/// <summary>A reload empties the screen mid-show: the page holds nothing the host drew on it until the host
/// draws it all again. Riftway's application menu is process-wide, so these share a collection with
/// <see cref="AppMenuTests"/> and put back what they found.</summary>
[Collection(AppMenuTests.Collection)]
public sealed class ScreenMenuTests : IDisposable
{
    private readonly Menu? _before = Menu.GetApplicationMenu();

    public void Dispose() => Menu.SetApplicationMenu(_before);

    // Why the screen can't keep Riftway's menu: its View menu is the one with Reload in it.
    [Fact]
    public void RiftwaysViewMenu_ReloadsThePage()
    {
        var view = new MenuItem { Role = MenuItemRole.ViewMenu };

        Assert.Contains(AllItems(view.Submenu!), i => i.Role == MenuItemRole.Reload);
    }

    [Fact]
    public void Apply_OnTheMac_LeavesNothingThatReloadsThePage()
    {
        // What the Mac ends up with when the screen sets no menu of its own: Riftway's View menu.
        Menu.SetApplicationMenu([new MenuItem { Role = MenuItemRole.ViewMenu }]);

        ScreenMenu.Apply(OSPlatform.OSX);

        var items = AllItems(Assert.IsType<Menu>(Menu.GetApplicationMenu()));
        Assert.DoesNotContain(items, i => i.Role is MenuItemRole.Reload or MenuItemRole.ForceReload);
        Assert.DoesNotContain(items, i => IsKeyR(i.Accelerator));
    }

    [Fact]
    public void Apply_OnTheMac_KeepsTheRestOfTheMenu()
    {
        ScreenMenu.Apply(OSPlatform.OSX);

        var menu = Assert.IsType<Menu>(Menu.GetApplicationMenu());
        Assert.Equal(
            [MenuItemRole.AppMenu, MenuItemRole.FileMenu, MenuItemRole.EditMenu, MenuItemRole.ViewMenu, MenuItemRole.WindowMenu],
            menu.Items.Select(i => i.Role));
        Assert.Contains(AllItems(menu.Items[0].Submenu!), i => i.Role == MenuItemRole.Quit);
        Assert.Contains(AllItems(menu.Items[2].Submenu!), i => i.Role == MenuItemRole.Paste);
        Assert.Equal(
            [MenuItemRole.ToggleDevTools, MenuItemRole.ResetZoom, MenuItemRole.ZoomIn, MenuItemRole.ZoomOut, MenuItemRole.ToggleFullScreen],
            menu.Items[3].Submenu!.Items.Where(i => i.Type != MenuItemType.Separator).Select(i => i.Role));
        Assert.Contains(AllItems(menu.Items[4].Submenu!), i => i.Role == MenuItemRole.Minimize);
    }

    [Theory]
    [InlineData("WINDOWS")]
    [InlineData("LINUX")]
    public void Apply_OffTheMac_LeavesNoMenuBar(string platform)
    {
        Menu.SetApplicationMenu([new MenuItem { Label = "File" }]);

        ScreenMenu.Apply(OSPlatform.Create(platform));

        Assert.Null(Menu.GetApplicationMenu());
    }

    [Fact]
    public void Program_SetsTheScreensOwnMenu()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "src", "KHost.LocalScreen", "Program.cs"));

        Assert.Contains("ScreenMenu.Apply(", program, StringComparison.Ordinal);
        Assert.DoesNotContain("AppMenu.Apply(", program.Replace("ScreenMenu.Apply(", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static List<MenuItem> AllItems(Menu menu) =>
        [.. menu.Items.SelectMany(i => i.Submenu is { } sub ? [i, .. AllItems(sub)] : new[] { i })];

    private static bool IsKeyR(string? accelerator) =>
        accelerator is not null && accelerator.Split('+')[^1].Equals("R", StringComparison.OrdinalIgnoreCase);

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (directory.GetFiles("KHost.slnx").Length > 0)
                return directory.FullName;
        }

        throw new InvalidOperationException($"No KHost.slnx above {AppContext.BaseDirectory}.");
    }
}
