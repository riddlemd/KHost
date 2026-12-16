using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Hosts;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>A dashboard shortcut to one venue setting (the Now Playing header's color-blind toggle
/// and lyrics offset, the break music bar's three): shows the setting as it is in effect and saves a
/// change to tonight's host when one is picked, else the venue (<see cref="TonightsSetting"/>).</summary>
/// <remarks>Read from the venue in effect, so it agrees with Edit Venue, and again on each change
/// from the window's shared reading (<see cref="SelectedVenueChanges"/>), so another console, Edit
/// Venue or another venue or host picked shows here. A save in flight keeps showing its own value.
/// A failed save says so in a flash and logs why. With no venue there is nowhere to keep the setting:
/// <see cref="HasVenue"/> is false, and the shortcut greys itself out.</remarks>
public abstract class VenueShortcutBase : ComponentBase, IDisposable
{
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private IHostsService Hosts { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private ILoggerFactory LoggerFactory { get; set; } = default!;

    private ILogger? _logger;

    /// <summary>Under the shortcut's own name, so a line in the log says which one failed.</summary>
    protected ILogger Logger => _logger ??= LoggerFactory.CreateLogger(GetType());

    /// <summary>For the shortcut's own extra subscriptions; disposed with it.</summary>
    protected SubscriptionSet Subscriptions { get; } = new();

    protected bool HasVenue { get; private set; }

    protected bool Saving { get; private set; }

    /// <summary>The setting's name as a sentence starts with it, for the flash and the log.</summary>
    protected abstract string SettingName { get; }

    /// <summary>True while what the shortcut shows is its own newer value, which a reading taken
    /// meanwhile must not replace.</summary>
    protected virtual bool Busy => Saving;

    /// <summary>Takes what the venue in effect holds; null with no venue selected.</summary>
    protected abstract void Show(Venue.VenueSettings? settings);

    protected override async Task OnInitializedAsync()
    {
        Subscriptions.Add(VenueChanges.Subscribe(venue => InvokeAsync(() => Reshow(venue?.Settings)).LogFailures(Logger)));

        await ReadAsync();
    }

    /// <summary>Takes the venue in effect as stored now, whatever the shortcut shows; no redraw.</summary>
    protected async Task ReadAsync() => Take((await Venues.ReadSelectedVenueAsync())?.Settings);

    /// <summary>Reads the venue again, for a change the shared reading does not cover.</summary>
    protected async Task RereadAsync()
    {
        if (Busy) return;

        Reshow((await Venues.ReadSelectedVenueAsync())?.Settings);
    }

    private void Reshow(Venue.VenueSettings? settings)
    {
        if (Busy) return;

        Take(settings);
        StateHasChanged();
    }

    private void Take(Venue.VenueSettings? settings)
    {
        HasVenue = settings is not null;
        Show(settings);
    }

    /// <summary>Applies <paramref name="change"/> to the settings in effect, saves it and shows the
    /// result; with no venue selected nothing is saved and the shortcut greys out.</summary>
    protected async Task SaveAsync(Action<Venue.VenueSettings> change)
    {
        Saving = true;
        try
        {
            Venue.VenueSettings? after = null;
            HasVenue = await SaveSettingAsync(settings =>
            {
                change(settings);
                after = settings.Clone();
            });
            if (HasVenue && after is not null)
                Show(after);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportSaveFailure(ex);
        }
        finally
        {
            Saving = false;
        }
    }

    /// <summary>Saves <paramref name="change"/> and nothing else: throws what the save throws.</summary>
    /// <returns>False with no venue selected, else true.</returns>
    protected Task<bool> SaveSettingAsync(Action<Venue.VenueSettings> change) => TonightsSetting.SaveAsync(Venues, Hosts, change);

    /// <summary>Tells the host the change was not kept, and the log why.</summary>
    protected void ReportSaveFailure(Exception ex)
    {
        Logger.LogWarning(ex, "{Setting} could not be saved", SettingName);
        Flash.Show($"{SettingName} could not be saved.", FlashType.Warning);
    }

    public virtual void Dispose()
    {
        Subscriptions.Dispose();
        GC.SuppressFinalize(this);
    }
}
