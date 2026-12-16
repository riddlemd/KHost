using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The venue setting "During a singer's song", picked from the break music bar: the icon is
/// the choice in effect, and its menu lists all three.</summary>
/// <remarks>Read from the venue as it is in effect, so it agrees with Edit Venue; saved to tonight's
/// host when one is picked, else the venue (<see cref="TonightsSetting"/>). A change mid-song applies
/// to that song's ending, which is when break music reads it. Greyed out with no venue.</remarks>
public partial class BreakMusicDuringSongPicker : IDisposable
{
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private IHostsService Hosts { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ILogger<BreakMusicDuringSongPicker> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private BreakMusicDuringSong _choice;
    private bool _hasVenue;
    private bool _saving;

    private string Title => $"During a singer's song: {BreakMusicDuringSongChoices.Label(_choice).ToLowerInvariant()}";

    /// <summary>The same pictures as the choice's words: carry on, a fresh track, or silent.</summary>
    internal static string IconOf(BreakMusicDuringSong choice) => choice switch
    {
        BreakMusicDuringSong.NewTrack => "skip-end-circle",
        BreakMusicDuringSong.KeepPlayingSilent => "volume-mute",
        _ => "pause-circle",
    };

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
        _choice = venue?.Settings.BreakMusicDuringSong ?? default;
    }

    private async Task PickAsync(BreakMusicDuringSong choice)
    {
        _saving = true;
        try
        {
            _hasVenue = await TonightsSetting.SaveAsync(Venues, Hosts, settings => settings.BreakMusicDuringSong = choice);
            if (_hasVenue)
                _choice = choice;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "During a singer's song could not be saved");
            Flash.Show("During a singer's song could not be saved.", FlashType.Warning);
        }
        finally
        {
            _saving = false;
        }
    }

    public void Dispose() => _subscriptions.Dispose();
}
