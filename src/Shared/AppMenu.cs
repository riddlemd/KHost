using System.Runtime.InteropServices;
using Riftway;

// Linked into both executables, like AppIcon.cs: the namespace differs so the test assembly can
// name each copy.
#if KHOST_LOCALSCREEN
namespace KHost.LocalScreen;
#else
namespace KHost.UserInterface;
#endif

/// <summary>Which application menu the app runs with.</summary>
/// <remarks>Riftway, as Electron, gives every window a File, Edit, View and Window menu unless the app sets
/// one. On Windows and Linux that menu is a bar inside each window: across the top of the karaoke screen,
/// and on the console with a View menu that reloads the page mid-show. KHost draws its own menus, so there
/// it has none. On macOS the menu is the bar at the top of the display and carries Copy, Paste and Quit, so
/// the default stays (the screen's copy minus View → Reload: ScreenMenu in KHost.LocalScreen).</remarks>
internal static class AppMenu
{
    internal static bool KeepsDefaultMenu(OSPlatform platform) => platform == OSPlatform.OSX;

    /// <summary>Call in <c>Ready</c>, before the first window: Riftway puts in its default menu after it.</summary>
    internal static void Apply(OSPlatform platform)
    {
        if (!KeepsDefaultMenu(platform))
            Menu.SetApplicationMenu(null);
    }
}
