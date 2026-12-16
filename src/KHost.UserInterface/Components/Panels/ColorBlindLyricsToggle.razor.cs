using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The selected venue's color-blind friendly lyrics, one click from the song.</summary>
/// <remarks>Read from the venue as it is in effect (<see cref="IVenuesService.ReadSelectedVenueAsync"/>),
/// so it agrees with Edit Venue; saved to tonight's host when one is picked, else the venue (the
/// venues service's rule for a save of that reading). A second console follows on the announcement
/// a save leads to. With no venue there is nowhere to keep it, so the button is greyed out.</remarks>
public partial class ColorBlindLyricsToggle : IDisposable
{
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private ILogger<ColorBlindLyricsToggle> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private bool _on;
    private bool _hasVenue;
    private bool _saving;

    private string Title => !_hasVenue
        ? "Color-blind friendly lyrics: select a venue to use it"
        : _on
            ? "Color-blind friendly lyrics: on — click to turn off"
            : "Color-blind friendly lyrics: off — click to turn on";

    protected override async Task OnInitializedAsync()
    {
        // The words changed (a save here or in Edit Venue), or another venue or host was picked.
        _subscriptions.Add(Broker.Subscribe<TimedLyricsSettingsChanged>(_ => InvokeAsync(RereadAsync).LogFailures(Logger)));
        _subscriptions.Add(VenueChanges.Subscribe(venue => InvokeAsync(() => Reshow(venue)).LogFailures(Logger)));

        Show(await Venues.ReadSelectedVenueAsync());
    }

    private async Task RereadAsync()
    {
        if (_saving) return;

        Reshow(await Venues.ReadSelectedVenueAsync());
    }

    private void Reshow(Venue? venue)
    {
        // A save in flight shows its own value rather than one read halfway through it.
        if (_saving) return;

        Show(venue);
        StateHasChanged();
    }

    private void Show(Venue? venue)
    {
        _hasVenue = venue is not null;
        _on = venue?.Settings.ColorBlindFriendlyLyrics == true;
    }

    private async Task ToggleAsync()
    {
        var on = !_on;

        _saving = true;
        try
        {
            // Read again rather than kept from the last render: the venue may have been edited since,
            // and only this setting is the button's to change.
            if (await Venues.ReadSelectedVenueAsync() is not { } venue)
            {
                _hasVenue = false;
                return;
            }

            if (venue.Settings.ColorBlindFriendlyLyrics != on)
            {
                venue.Settings.ColorBlindFriendlyLyrics = on;
                await Venues.UpdateAsync(venue);
            }

            _on = on;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Color-blind friendly lyrics could not be saved");
            Flash.Show("Color-blind friendly lyrics could not be saved.", FlashType.Warning);
        }
        finally
        {
            _saving = false;
        }
    }

    public void Dispose() => _subscriptions.Dispose();
}
