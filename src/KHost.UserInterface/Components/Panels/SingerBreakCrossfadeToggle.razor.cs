using KHost.Abstractions.Models;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The venue setting "Singer break crossfade", one click from the break music bar.</summary>
/// <remarks>Switched mid-song, it applies to that song's ending, which is when break music reads it.
/// Reading and saving: <see cref="VenueShortcutBase"/>.</remarks>
public partial class SingerBreakCrossfadeToggle : VenueShortcutBase
{
    private bool _on;

    protected override string SettingName => "Singer break crossfade";

    private string Title => HasVenue
        ? $"Singer break crossfade: {(_on ? "on" : "off")}"
        : "Singer break crossfade: select a venue to use it";

    protected override void Show(Venue.VenueSettings? settings) => _on = settings?.CrossfadeIntoBreakMusic == true;

    private Task ToggleAsync()
    {
        var on = !_on;
        return SaveAsync(settings => settings.CrossfadeIntoBreakMusic = on);
    }
}
