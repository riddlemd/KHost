using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services.Playback;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace KHost.UserInterface.Components.Panels;

public partial class SongControls : IDisposable
{
    [Inject] private IPlaybackService PlaybackService { get; set; } = default!;
    [Inject] private IVenuesService Venues { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private SelectedVenueChanges VenueChanges { get; set; } = default!;
    [Inject] private ILogger<SongControls> Logger { get; set; } = default!;
    [Inject] private IShortPlayback ShortPlayback { get; set; } = default!;
    [Inject] private ISongVolumeControl SongVolume { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    // The readout follows the thumb, but the service only hears the value the host let go of: a
    // drag emits dozens, and each one is a database write, an announcement and a settle restarted.
    private SongControlValues _values = new();

    // The voices are deliberately not part of this. Lead sits at zero and backing at the house
    // setting on every song, so counting them would leave the trigger marked all night. The song
    // volume is: it rests at 100 on every file, so one turned up or down is worth seeing.
    private bool IsChanged => _values.Pitch != 0 || _values.Tempo != 0 || _values.SongVolume != SongVolumeLevels.Default;

    /// <summary>The selected venue's shape (tonight's host's, when they keep their own), kept here
    /// rather than read per render: read at start and again when the venue, a host or a save changes it.
    /// No venue draws sliders.</summary>
    private SongControlStyle _style;

    /// <summary>A short version plays at the written key and tempo, and playback refuses a change
    /// (Beta: short mode), so the sliders hold still rather than show one that never happened.</summary>
    private bool IsShort => PlaybackService.CurrentMedia is { } media && ShortPlayback.TimelineFor(media.Id) is not null;

    /// <summary>Says so on the closed trigger, or a transposed song is invisible until it plays.</summary>
    private string TriggerTitle => IsChanged
        ? $"Performance Settings: key {SongAdjustmentDisplay.FormatPitch(_values.Pitch)}, tempo {SongAdjustmentDisplay.FormatTempo(_values.Tempo)}, output volume {_values.SongVolume}%"
        : "Performance Settings";

    protected override async Task OnInitializedAsync()
    {
        SyncFromService();

        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => InvokeAsync(() =>
        {
            SyncFromService();
            StateHasChanged();
        })));

        _subscriptions.Add(Broker.Subscribe<ShortPlaybackChanged>(_ => InvokeAsync(StateHasChanged)));

        // Another venue or host picked, or a venue saved (Edit Venue): its shape from now on.
        _subscriptions.Add(VenueChanges.Subscribe(venue => InvokeAsync(() =>
        {
            ShowStyle(venue);
            StateHasChanged();
        }).LogFailures(Logger)));

        ShowStyle(await Venues.ReadSelectedVenueAsync());
    }

    private void ShowStyle(Venue? venue)
        => _style = venue?.Settings.SongControlStyle ?? SongControlStyle.Sliders;

    private void SyncFromService()
    {
        _values = new SongControlValues
        {
            Pitch = PlaybackService.Pitch,
            Tempo = PlaybackService.Tempo,
            Lead = PlaybackService.LeadVolume,
            Backing = PlaybackService.BackingVolume,
            Voices = new Dictionary<string, int>(PlaybackService.VoiceVolumes),
            SongVolume = SongVolume.SongVolume,
        };
    }

    private bool _open;

    // Opening re-reads rather than trusting what the panel was left holding: a drag abandoned
    // without releasing commits nothing and announces nothing, so only this puts the thumb back.
    private void Toggle()
    {
        _open = !_open;

        if (_open) SyncFromService();
    }

    private void Close() => _open = false;

    private void OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape") Close();
    }

    /// <summary>Bound so the trigger's marking re-renders with the drag; the list holds the value.</summary>
    private void OnInput(SongControlChange change) { }

    private Task CommitAsync(SongControlChange change) => change.Setting switch
    {
        SongControlSetting.Pitch => PlaybackService.SetPitchAsync(change.Value),
        SongControlSetting.Tempo => PlaybackService.SetTempoAsync(change.Value),
        SongControlSetting.Lead => PlaybackService.SetLeadVolumeAsync(change.Value),
        SongControlSetting.Backing => PlaybackService.SetBackingVolumeAsync(change.Value),
        SongControlSetting.Voice when change.Voice is not null => PlaybackService.SetVoiceVolumeAsync(change.Voice, change.Value),
        SongControlSetting.SongVolume => SongVolume.SetSongVolumeAsync(change.Value),
        _ => Task.CompletedTask,
    };

    public void Dispose() => _subscriptions.Dispose();
}
