using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The selected venue's color-blind friendly lyrics, one click from the song.</summary>
/// <remarks>Reading and saving: <see cref="VenueShortcutBase"/>; read again too when the words'
/// adjustments move.</remarks>
public partial class ColorBlindLyricsToggle : VenueShortcutBase
{
    [Inject] private IMessageBroker Broker { get; set; } = default!;

    private bool _on;

    protected override string SettingName => "Color-blind friendly lyrics";

    private string Title => !HasVenue
        ? "Color-blind friendly lyrics: select a venue to use it"
        : _on
            ? "Color-blind friendly lyrics: on — click to turn off"
            : "Color-blind friendly lyrics: off — click to turn on";

    protected override Task OnInitializedAsync()
    {
        // The words changed (a save here or in Edit Venue).
        Subscriptions.Add(Broker.Subscribe<TimedLyricsSettingsChanged>(_ => InvokeAsync(RereadAsync).LogFailures(Logger)));

        return base.OnInitializedAsync();
    }

    protected override void Show(Venue.VenueSettings? settings) => _on = settings?.ColorBlindFriendlyLyrics == true;

    private Task ToggleAsync()
    {
        var on = !_on;
        return SaveAsync(settings => settings.ColorBlindFriendlyLyrics = on);
    }
}
