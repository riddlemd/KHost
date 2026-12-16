using System.Runtime.InteropServices;
using Riftway;

namespace KHost.LocalScreen;

/// <summary>The screen's application menu.</summary>
/// <remarks>On macOS the screen keeps Riftway's default menu (Quit, Copy, Window and the rest) except View → Reload
/// and Force Reload (Cmd+R, Cmd+Shift+R): a reload loads the page again, empty, while the room watches. With no
/// menu item for them those keys reach the page, which ignores them. Elsewhere there is no menu bar, as on the
/// console (<see cref="AppMenu"/>).</remarks>
internal static class ScreenMenu
{
    /// <summary>Call in <c>Ready</c>, before the first window: Riftway puts in its default menu after it.</summary>
    internal static void Apply(OSPlatform platform)
    {
        if (AppMenu.KeepsDefaultMenu(platform))
            Menu.SetApplicationMenu(ForTheMac());
        else
            AppMenu.Apply(platform);
    }

    /// <summary>Riftway's default macOS menu with no page reload in it. The role menus fill themselves in as
    /// Riftway's default does; only View is spelled out, since Riftway's own View menu starts with the reloads.</summary>
    internal static Menu ForTheMac() =>
    [
        new MenuItem { Role = MenuItemRole.AppMenu },
        new MenuItem { Role = MenuItemRole.FileMenu },
        new MenuItem { Role = MenuItemRole.EditMenu },
        new MenuItem
        {
            Role = MenuItemRole.ViewMenu,
            Submenu =
            [
                new MenuItem { Role = MenuItemRole.ToggleDevTools },
                new MenuItem { Type = MenuItemType.Separator },
                new MenuItem { Role = MenuItemRole.ResetZoom },
                new MenuItem { Role = MenuItemRole.ZoomIn },
                new MenuItem { Role = MenuItemRole.ZoomOut },
                new MenuItem { Type = MenuItemType.Separator },
                new MenuItem { Role = MenuItemRole.ToggleFullScreen },
            ],
        },
        new MenuItem { Role = MenuItemRole.WindowMenu },
    ];
}
