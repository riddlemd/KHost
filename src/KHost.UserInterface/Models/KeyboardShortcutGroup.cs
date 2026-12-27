namespace KHost.UserInterface.Models;

public sealed record KeyboardShortcut(string[] Keys, string Description);

public sealed record KeyboardShortcutGroup(string Title, KeyboardShortcut[] Shortcuts, string? Note = null);

/// <summary>What the shortcuts dialog lists; a new shortcut has to be added here too.</summary>
/// <remarks>This dialog is the only place a host discovers one, so a missing entry is invisible.</remarks>
public static class KeyboardShortcuts
{
    // Ctrl reads better in a hint than a platform switch would, and shortcuts.js takes either.
    private const string Accel = "ctrl";

    public static readonly IReadOnlyList<KeyboardShortcutGroup> All =
    [
        new("General",
        [
            new(["?"], "Open help and keyboard shortcuts"),
            new([Accel, "b"], "Open or close the Sound Board"),
            new([Accel, "f"], "Search App Settings or Edit Venue, whichever is open"),
            new(["esc"], "Close the dialog on top; an edit dialog with changes asks first"),
        ],
        "Esc closes an open list or menu first, and empties a settings search before closing its dialog. Cmd works as well as Ctrl."),

        new("Panels",
        [
            new([Accel, "1"], "Focus the new singer's name field"),
            new([Accel, "2"], "Focus song search"),
            new([Accel, "3"], "Focus the singer queue"),
            new([Accel, "4"], "Focus the selected singer's songs"),
        ],
        "Cmd works as well as Ctrl. Ctrl+3 needs a singer in the queue, Ctrl+4 a selected singer."),

        new("Now playing",
        [
            new([Accel, "enter"], "Play the top singer's next song"),
            new([Accel, "shift", "enter"], "Announce the next singer, or hide the card while it is up"),
            new([Accel, "alt", "enter"], "Pause or resume the song"),
            new([Accel, "alt", "backspace"], "Restart the song from the beginning"),
            new([Accel, "backspace"], "Stop the song or ad"),
        ],
        "Cmd works as well as Ctrl, and Option as Alt on a Mac. Outside text fields, where these keys "
        + "edit text instead. Does nothing while its button would be disabled or hidden."),

        new("Singer queue",
        [
            new(["↑"], "Select the singer above"),
            new(["↓"], "Select the singer below"),
            new(["shift", "↑"], "Move the selected singer up the queue"),
            new(["shift", "↓"], "Move the selected singer down the queue"),
            new(["delete"], "Remove the selected singer (backspace too)"),
        ],
        "Click a singer first, or press Ctrl+3. The keys act on the list holding focus; removing asks "
        + "first when the venue says to."),

        new("Singer's songs",
        [
            new(["↑"], "Select the song above"),
            new(["↓"], "Select the song below"),
            new(["shift", "↑"], "Move the selected song up the queue"),
            new(["shift", "↓"], "Move the selected song down the queue"),
            new(["delete"], "Remove the selected song (backspace too)"),
        ],
        "Click a song first, for the same reason. Removing asks first when the venue says to, "
        + "and the singer or song on stage cannot be removed."),

        new("Song search",
        [
            new(["↓"], "From the search box, move into the results"),
            new(["↑"], "Select the result above; from the first, back to the search box"),
            new(["enter"], "Queue the selected result for the selected singer"),
            new(["alt", "←"], "In the search box, switch to the previous search source"),
            new(["alt", "→"], "In the search box, switch to the next search source"),
        ],
        "Switching source does not search; press Enter to run it. Option works as Alt on a Mac."),

        new("Sound Board",
        [
            new(["1 … 8"], "Play a pad in the top row"),
            new(["Q … I"], "Play a pad in the middle row"),
            new(["A … K"], "Play a pad in the bottom row"),
            new(["Z … ,"], "Play a pad in the song row"),
        ],
        "While the Sound Board is open, outside text fields. Each pad shows its key; an empty pad does nothing."),
    ];
}
