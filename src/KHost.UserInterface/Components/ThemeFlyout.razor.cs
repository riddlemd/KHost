using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>The theme list the settings menu and the setup wizard's theme menu both show.</summary>
public partial class ThemeFlyout
{
    [Inject] private IThemeService ThemeService { get; set; } = default!;

    /// <summary>Raised once a choice is made, so the menu can close.</summary>
    [Parameter] public EventCallback Done { get; set; }

    // A custom theme carries a name of its own; only a built-in is named by its filename.
    internal static string NameOf(IThemeService themes, string? theme)
        => string.IsNullOrEmpty(theme) ? "" : themes.DisplayNameFor(theme);

    // Alphabetical by the name shown, whichever source a theme comes from (built-in, plugin or custom).
    private IEnumerable<string> SortedThemes
        => ThemeService.AvailableThemes.OrderBy(t => NameOf(ThemeService, t), StringComparer.CurrentCultureIgnoreCase);

    private async Task SelectThemeAsync(string theme)
    {
        await ThemeService.SetThemeAsync(theme);

        await Done.InvokeAsync();
    }
}
