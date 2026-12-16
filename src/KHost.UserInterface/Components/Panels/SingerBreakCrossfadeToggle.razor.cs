using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The venue setting "Singer break crossfade", one click from the break music bar.</summary>
/// <remarks>Read from the venue as it is in effect, so it agrees with Edit Venue; saved to tonight's
/// host when one is picked, else the venue (<see cref="TonightsSetting"/>). Switched mid-song, it
/// applies to that song's ending, which is when break music reads it. Greyed out with no venue.</remarks>
public partial class SingerBreakCrossfadeToggle : IDisposable
{
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private IHostsService Hosts { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ILogger<SingerBreakCrossfadeToggle> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private bool _on;
    private bool _hasVenue;
    private bool _saving;

    private string Title => _hasVenue
        ? $"Singer break crossfade: {(_on ? "on" : "off")}"
        : "Singer break crossfade: select a venue to use it";

    protected override async Task OnInitializedAsync()
    {
        // Saved here, in Edit Venue or on another console, or another venue or host picked.
        _subscriptions.Add(VenueChanges.Subscribe(venue => InvokeAsync(() => Reshow(venue)).LogFailures(Logger)));

        Show(await Venues.ReadSelectedVenueAsync());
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
        _on = venue?.Settings.CrossfadeIntoBreakMusic == true;
    }

    private async Task ToggleAsync()
    {
        var on = !_on;

        _saving = true;
        try
        {
            _hasVenue = await TonightsSetting.SaveAsync(Venues, Hosts, settings => settings.CrossfadeIntoBreakMusic = on);
            if (_hasVenue)
                _on = on;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Singer break crossfade could not be saved");
            Flash.Show("Singer break crossfade could not be saved.", FlashType.Warning);
        }
        finally
        {
            _saving = false;
        }
    }

    public void Dispose() => _subscriptions.Dispose();
}
