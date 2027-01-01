using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The Preview panel: <see cref="HostLyricsDisplay"/> in a card, shown by the selected venue's
/// <see cref="Venue.VenueSettings.ShowPreviewPanel"/>.</summary>
public partial class PreviewPanel : IDisposable
{
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private ILogger<PreviewPanel> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();
    private bool _show;

    protected override async Task OnInitializedAsync()
    {
        // Another venue or host picked, or a venue saved (Edit Venue): its choice from now on.
        _subscriptions.Add(VenueChanges.Subscribe(venue => InvokeAsync(() =>
        {
            Show(venue);
            StateHasChanged();
        }).LogFailures(Logger)));

        Show(await Venues.ReadSelectedVenueAsync());
    }

    // No venue selected yet is the default: on.
    private void Show(Venue? venue) => _show = venue?.Settings.ShowPreviewPanel ?? true;

    public void Dispose() => _subscriptions.Dispose();
}
