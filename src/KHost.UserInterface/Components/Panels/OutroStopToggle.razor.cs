using KHost.Abstractions.Models;
using KHost.Domain.Services.Playback;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The venue setting "Stop after the last lyric", one click from the break music bar: on
/// brings back the last seconds used (5 s if none ever were), off sets it to Off.</summary>
/// <remarks>Switching it on mid-song applies to that song's outro too (the playback service reads
/// its words). Reading and saving: <see cref="VenueShortcutBase"/>.</remarks>
public partial class OutroStopToggle : VenueShortcutBase
{
    private bool _on;
    private int _seconds;
    private int _lastSeconds = OutroStop.DefaultLastSeconds;

    protected override string SettingName => "Stop after the last lyric";

    private string Title(int seconds) => !HasVenue
        ? "Stop after the last lyric: select a venue to use it"
        : _on
            ? $"Stop after the last lyric: on, {seconds} s — click to turn off"
            : $"Stop after the last lyric: off — click to turn on ({seconds} s)";

    protected override void Show(Venue.VenueSettings? settings)
    {
        _seconds = OutroStop.Of(settings);
        _on = _seconds > 0;
        _lastSeconds = OutroStop.LastOf(settings);
    }

    private Task ToggleAsync(bool on) => SaveAsync(settings => OutroStop.Turn(settings, on));
}
