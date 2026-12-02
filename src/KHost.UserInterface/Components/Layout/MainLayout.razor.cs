using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Layout;

public partial class MainLayout
{
    [Inject] private NavigationManager NavigationManager { get; set; } = default!;

    // The console owns the viewport and never scrolls; every other page scrolls as a document,
    // which takes the status bar with it.
    private bool IsMainPage =>
        string.IsNullOrEmpty(NavigationManager.ToBaseRelativePath(NavigationManager.Uri).Split('?', '#')[0].Trim('/'));
}
