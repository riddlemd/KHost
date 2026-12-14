using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The marquee's colors, kept with the venue's other screen colors and shown whether
/// the marquee is on or not, so they can be set before it is.</summary>
public partial class EditVenueMarqueeColors
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    // What each color left unset is drawn in, as the screen resolves it: the theme, else the
    // screen's own, the divider following the band's text as the screen's does.
    private (string Color, string From) Background
        => EditVenueTheme.FallbackFor(Model.ThemeShadowColor, "shadow", ScreenColorDefaults.MarqueeBackground);

    private (string Color, string From) TextColor
        => EditVenueTheme.FallbackFor(Model.ThemeTextColor, "text", ScreenColorDefaults.MarqueeText);

    private (string Color, string From) Singer
        => EditVenueTheme.FallbackFor(Model.ThemePrimaryColor, "primary", ScreenColorDefaults.MarqueeSinger);

    private (string Color, string From) Song
        => EditVenueTheme.FallbackFor(Model.ThemeHighlightColor, "highlight", ScreenColorDefaults.MarqueeSong);

    private (string Color, string From) Divider
        => Model.ThemePrimaryColor is { } primary ? (primary, "the theme's primary") : (Model.MarqueeTextColor ?? TextColor.Color, "the marquee's text, faintly");
}
