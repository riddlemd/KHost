using KHost.Abstractions.Models;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The selected venue's Preview panel, one click from the song: the same setting as Edit Venue's
/// "Show the Preview panel" (<see cref="Venue.VenueSettings.ShowPreviewPanel"/>).</summary>
/// <remarks>Reading and saving: <see cref="VenueShortcutBase"/>. The save announces the venue, so the
/// panel itself (<see cref="PreviewPanel"/>) follows.</remarks>
public partial class PreviewPanelToggle : VenueShortcutBase
{
    private bool _on;

    protected override string SettingName => "The Preview panel";

    private string Title => !HasVenue
        ? "Preview panel: select a venue to use it"
        : _on
            ? "Preview panel: on — click to turn off"
            : "Preview panel: off — click to turn on";

    // No venue is the setting's default: on.
    protected override void Show(Venue.VenueSettings? settings) => _on = settings?.ShowPreviewPanel ?? true;

    private Task ToggleAsync()
    {
        var on = !_on;
        return SaveAsync(settings => settings.ShowPreviewPanel = on);
    }
}
