using System.Runtime.InteropServices;
using KHost.UserInterface;
using Riftway;

namespace KHost.UnitTests.UserInterface;

/// <summary>Covers the source both executables compile; LocalScreen's copy differs only by namespace.
/// Riftway's application menu is process-wide, so each test puts back what it found.</summary>
public sealed class AppMenuTests : IDisposable
{
    private readonly Menu? _before = Menu.GetApplicationMenu();

    public void Dispose() => Menu.SetApplicationMenu(_before);

    [Theory]
    [InlineData("WINDOWS")]
    [InlineData("LINUX")]
    public void Apply_OffTheMac_LeavesWindowsWithNoMenuBar(string platform)
    {
        Menu.SetApplicationMenu([new MenuItem { Label = "File" }]);

        AppMenu.Apply(OSPlatform.Create(platform));

        Assert.Null(Menu.GetApplicationMenu());
    }

    [Fact]
    public void Apply_OnTheMac_KeepsTheMenuBar()
    {
        var menu = new Menu { new MenuItem { Label = "File" } };
        Menu.SetApplicationMenu(menu);

        AppMenu.Apply(OSPlatform.OSX);

        Assert.Same(menu, Menu.GetApplicationMenu());
    }
}
