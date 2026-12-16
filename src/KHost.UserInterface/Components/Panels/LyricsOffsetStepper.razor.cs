using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>The selected venue's lyrics offset in the Now Playing header, tuned 10 ms a click while a
/// song plays, shown only when App Settings turns it on, a venue is selected and the song has timed
/// words.</summary>
/// <remarks>Read from the venue as it is in effect, so it agrees with Edit Venue; saved to tonight's
/// host when one is picked, else the venue (the venues service's rule for a save of that reading).
/// Clicks are not held back for their saves: each moves the value at once, and the saves run one at
/// a time with whatever value is newest, so a burst ends on the last click.</remarks>
public partial class LyricsOffsetStepper : IDisposable
{
    internal const int Step = 10;

    /// <summary>Whether the loaded song has words KHost draws or burns in, the only words an offset moves.</summary>
    [Parameter] public bool SongHasTimedLyrics { get; set; }

    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private ILogger<LyricsOffsetStepper> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    private bool _shown;
    private int _offset;

    private string Label => _offset switch
    {
        0 => "0 ms",
        > 0 => $"+{_offset} ms",
        _ => $"−{-_offset} ms",
    };

    private string Title => _offset switch
    {
        0 => "Lyrics offset: none",
        > 0 => $"Words shown {_offset} ms later than the music — click to set back to 0",
        _ => $"Words shown {-_offset} ms earlier than the music — click to set back to 0",
    };

    protected override async Task OnInitializedAsync()
    {
        // The offset moved, by a save here or in Edit Venue, or another venue was selected.
        _subscriptions.Add(Broker.Subscribe<TimedLyricsSettingsChanged>(_ => InvokeAsync(RereadAsync).LogFailures(Logger)));
        _subscriptions.Add(VenueChanges.Subscribe(venue => InvokeAsync(() => Reshow(venue)).LogFailures(Logger)));

        await ReadSavedAsync();
    }

    private async Task RereadAsync()
    {
        if (_saveLock.CurrentCount == 0) return;

        Reshow(await Venues.ReadSelectedVenueAsync());
    }

    private void Reshow(Venue? venue)
    {
        // A burst still saving keeps its own newest value rather than jumping back to an older save.
        if (_saveLock.CurrentCount == 0) return;

        Show(venue);
        StateHasChanged();
    }

    private async Task ReadSavedAsync() => Show(await Venues.ReadSelectedVenueAsync());

    private void Show(Venue? venue)
    {
        // With no venue there is nowhere to keep an offset.
        _shown = venue is not null && (AppSettings.Current?.ShowLyricsOffsetControl ?? false);
        _offset = LyricsOffset.ClampMilliseconds(venue?.Settings.LyricsOffsetMilliseconds ?? 0);
    }

    private Task MoveAsync(int by)
    {
        _offset = LyricsOffset.ClampMilliseconds(_offset + by);
        return SaveAsync();
    }

    private Task ResetAsync()
    {
        _offset = 0;
        return SaveAsync();
    }

    private async Task SaveAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            try
            {
                // Read again rather than kept from the last render: the venue may have been edited since,
                // and only the offset is this control's to change.
                if (await Venues.ReadSelectedVenueAsync() is not { } venue) return;
                if (venue.Settings.LyricsOffsetMilliseconds == _offset) return;

                venue.Settings.LyricsOffsetMilliseconds = _offset;
                await Venues.UpdateAsync(venue);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "The lyrics offset could not be saved");
                Flash.Show("The lyrics offset could not be saved.", FlashType.Warning);
                await ReadSavedAsync();
            }
        }
        finally
        {
            _saveLock.Release();
        }
    }

    // The save lock is not disposed: a save still running when the dashboard closes releases it
    // afterwards, and a disposed one throws out of the click. It holds nothing until someone asks
    // for its wait handle, which nothing here does.
    public void Dispose() => _subscriptions.Dispose();
}
