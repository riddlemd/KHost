using KHost.Abstractions.Models;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The venue setting "During a singer's song", picked from the break music bar: the icon is
/// the choice in effect, and its menu lists all three.</summary>
/// <remarks>A change mid-song applies to that song's ending, which is when break music reads it.
/// Reading and saving: <see cref="VenueShortcutBase"/>.</remarks>
public partial class BreakMusicDuringSongPicker : VenueShortcutBase
{
    private BreakMusicDuringSong _choice;

    protected override string SettingName => "During a singer's song";

    private string Title => $"During a singer's song: {BreakMusicDuringSongChoices.Label(_choice).ToLowerInvariant()}";

    /// <summary>The same pictures as the choice's words: carry on, a fresh track, or silent.</summary>
    internal static string IconOf(BreakMusicDuringSong choice) => choice switch
    {
        BreakMusicDuringSong.NewTrack => "skip-end-circle",
        BreakMusicDuringSong.KeepPlayingSilent => "volume-mute",
        _ => "pause-circle",
    };

    protected override void Show(Venue.VenueSettings? settings) => _choice = settings?.BreakMusicDuringSong ?? default;

    private Task PickAsync(BreakMusicDuringSong choice) => SaveAsync(settings => settings.BreakMusicDuringSong = choice);
}
