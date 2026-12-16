using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;
using KHost.Domain.Services.Playback;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The venue setting "Stop after the last lyric", one click from the break music bar: on
/// brings back the last seconds used (5 s if none ever were), off sets it to Off.</summary>
/// <remarks>Read from the venue as it is in effect, so it agrees with Edit Venue; saved to tonight's
/// host when one is picked, else the venue (<see cref="TonightsSetting"/>). Switching it on mid-song
/// applies to that song's outro too (the playback service reads its words). Greyed out with no venue.</remarks>
public partial class OutroStopToggle : IDisposable
{
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private IHostsService Hosts { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ILogger<OutroStopToggle> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private bool _on;
    private int _seconds;
    private int _lastSeconds = OutroStop.DefaultLastSeconds;
    private bool _hasVenue;
    private bool _saving;

    private string Title(int seconds) => !_hasVenue
        ? "Stop after the last lyric: select a venue to use it"
        : _on
            ? $"Stop after the last lyric: on, {seconds} s — click to turn off"
            : $"Stop after the last lyric: off — click to turn on ({seconds} s)";

    protected override async Task OnInitializedAsync()
    {
        // Saved here, in Edit Venue or on another console, or another venue or host picked.
        _subscriptions.Add(Broker.Subscribe<SelectedVenueChanged>(_ => InvokeAsync(RereadAsync).LogFailures(Logger)));

        await ReadAsync();
    }

    private async Task RereadAsync()
    {
        // A save in flight shows its own value rather than one read halfway through it.
        if (_saving) return;

        await ReadAsync();
        StateHasChanged();
    }

    private async Task ReadAsync()
    {
        var settings = (await Venues.ReadSelectedVenueAsync())?.Settings;
        Show(settings);
    }

    private void Show(Venue.VenueSettings? settings)
    {
        _hasVenue = settings is not null;
        _seconds = OutroStop.Of(settings);
        _on = _seconds > 0;
        _lastSeconds = OutroStop.LastOf(settings);
    }

    private async Task ToggleAsync(bool on)
    {
        _saving = true;
        try
        {
            Venue.VenueSettings? after = null;
            _hasVenue = await TonightsSetting.SaveAsync(Venues, Hosts, settings =>
            {
                OutroStop.Turn(settings, on);
                after = settings.Clone();
            });
            if (_hasVenue && after is not null)
                Show(after);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Stop after the last lyric could not be saved");
            Flash.Show("Stop after the last lyric could not be saved.", FlashType.Warning);
        }
        finally
        {
            _saving = false;
        }
    }

    public void Dispose() => _subscriptions.Dispose();
}
