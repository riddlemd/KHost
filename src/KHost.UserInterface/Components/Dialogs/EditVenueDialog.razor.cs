using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Hosts;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <remarks>With a host picked, one dialog with two targets: it opens on the venue's own settings
/// (Venue mode, saved as before), and the "Saving to" switch turns it to the host's view, the venue
/// with the host's settings on (Host mode), where Save stores only the host's own settings and hands
/// the caller null, since the venue has nothing to store.</remarks>
public partial class EditVenueDialog : IAsyncDisposable
{
    private const string _rootClassName = "kh-venue-edit-dialog";

    [Parameter] public Venue? Venue { get; set; }

    [Parameter] public EventCallback<Venue> OnSave { get; set; }

    [Inject] private IVisualisationPlaylistService VisualisationPlaylists { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private IScreenLayoutDraftService Drafts { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IHostsService Hosts { get; set; } = default!;

    private bool _isNew;

    // The model the form is bound to, holding the target in view. The form keeps one model and one
    // EditContext for good (an input cannot follow a new EditContext), so a switch of target swaps
    // every value between this and _other rather than the instance.
    private EditVenueModel _model = new();
    private EditVenueModel? _other;
    private HostSelection? _host;
    private HostOverrideContext? _overrides;

    // Whether the screen is showing this dialog's unsaved layout. Held here rather than in the
    // section, since however the dialog goes (Save, Cancel, the X, torn down) the draft goes with it.
    private bool _showingDraft;

    // Set by a refused save and acted on once the messages are on the page: they are not until the
    // render that follows it.
    private bool _revealErrors;

    private IReadOnlyList<VisualisationPlaylist> _visualisationPlaylists = [];

    // DialogHost keys every dialog by request id, so a fresh instance is created per open; this
    // runs exactly once with Venue already bound.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_revealErrors)
            return;

        _revealErrors = false;
        await JS.InvokeVoidAsync("openSectionsWithErrors", ".kh-venue-settings");
    }

    /// <summary>Both targets' values, whichever is in view, so a switch alone is no change.</summary>
    protected override object? Draft => _other is null ? _model : HostMode ? new[] { _other, _model } : new[] { _model, _other };

    private bool HostMode => _overrides?.HostMode == true;

    private string Title => HostMode ? $"Edit Venue — as {_host!.Name}" : _isNew ? "Add Venue" : "Edit Venue";

    private string SaveText => HostMode ? $"Save for {_host!.Name}" : "Save";

    private string RootClass => HostMode ? $"{_rootClassName} {_rootClassName}--host" : _rootClassName;

    private string TargetNote => HostMode
        ? $"Changes are {_host!.Name}'s own, at every venue. The rest follows {Venue!.Name}."
        : $"Changes are {Venue!.Name}'s. Rows marked {_host!.Name} use {_host.Name}'s value tonight.";

    protected override async Task OnInitializedAsync()
    {
        _isNew = Venue is null;
        var defaults = NewVenueDefaults.From(AppSettings.Current);
        _model = EditVenueModel.From(Venue, defaults);
        EditContext = new EditContext(_model);

        if (Venue is { } venue && Hosts.Selected is { } host)
        {
            _host = host;
            var merged = WithHostSettings(venue, host);
            _other = Tidied(EditVenueModel.From(merged, defaults));
            _overrides = new HostOverrideContext(host.Name, host.Keys, () => HostMode ? _model : _other, Tidied(EditVenueModel.From(merged, defaults)),
                () => Tidied(EditVenueModel.From(venue, defaults)), StateHasChanged);
        }

        // Read when the dialog opens, not held, since a new playlist would be missing.
        _visualisationPlaylists = await VisualisationPlaylists.ReadAllWithoutEntriesAsync();
    }

    protected override void OnInvalidSubmit() => _revealErrors = true;

    protected override async Task SaveAsync()
    {
        if (HostMode)
        {
            await SaveForHostAsync();
            return;
        }

        // Applied to a copy, never to Venue itself: a save the caller ends up refusing must leave
        // nothing half-edited on the instance the rest of the app is still showing.
        var venue = Venue is null
            ? new Venue { Id = _model.Id, Name = _model.Name }
            : new Venue
            {
                Id = Venue.Id,
                Name = Venue.Name,
                NameFolded = Venue.NameFolded,
                Notes = Venue.Notes,
                Address = Venue.Address,
                Phone = Venue.Phone,
                Enabled = Venue.Enabled,
                Settings = Venue.Settings.Clone(),
            };

        _model.ApplyTo(venue);

        // DialogHost closes after awaiting this itself; closing again here would also fire
        // OnClose's onCancel, marking a successful save as a cancel.
        try
        {
            await OnSave.InvokeAsync(venue);
        }
        catch (KHostException refused)
        {
            // A name another venue has: the host's to correct, here, with every other section's
            // edits and the screen's draft kept. DialogHost closes only after a save returns.
            Flash.Show(refused.WhatHappened, FlashType.Warning);
            return;
        }

        // After the save, so the screen goes from the draft straight to the same layout saved.
        await ClearDraftAsync();
    }

    /// <summary>Only the host's own settings: kept as saved, or as now set where changed or new. The
    /// venue row is never written.</summary>
    private async Task SaveForHostAsync()
    {
        var (host, overrides, venue) = (_host!, _overrides!, Venue!);

        var applied = WithHostSettings(venue, host);
        _model.ApplyTo(applied);

        var changed = overrides.ChangedKeys();
        var own = VenueSettingsOverrides.Pick(applied.Settings, changed);
        foreach (var key in overrides.HostKeys().Except(changed))
            own[key] = host.Overrides[key]?.DeepClone();

        // Anything of theirs this dialog has no row for is theirs still.
        foreach (var key in host.Keys.Where(key => !EditVenueModel.SettingsKeys.Values.Contains(key)))
            own[key] = host.Overrides[key]?.DeepClone();

        await Hosts.SaveOverridesAsync(host.Id, own);

        // Null: nothing for the caller to store. DialogHost closes after it.
        await OnSave.InvokeAsync(null!);
    }

    /// <summary>Switches what Save stores: the venue's own settings, or the host's.</summary>
    private void ShowTarget(bool host)
    {
        if (_overrides is null || _other is null || host == HostMode)
            return;

        // Every value changes hands; the instances stay, so the form and its inputs stay too.
        foreach (var property in typeof(EditVenueModel).GetProperties().Where(p => p.CanRead && p.CanWrite))
        {
            var shown = property.GetValue(_model);
            property.SetValue(_model, property.GetValue(_other));
            property.SetValue(_other, shown);
        }

        _overrides.HostMode = host;
    }

    /// <summary>A copy of the venue wearing the host's settings: the host's view.</summary>
    private static Venue WithHostSettings(Venue venue, HostSelection host) => new()
    {
        Id = venue.Id,
        Name = venue.Name,
        Notes = venue.Notes,
        Enabled = venue.Enabled,
        Settings = VenueSettingsOverrides.Merge(venue.Settings, host.Overrides),
    };

    /// <summary>The layout as the Screen layout section tidies it on opening, so a view it never
    /// opened on compares equal to one it did.</summary>
    private static EditVenueModel Tidied(EditVenueModel model)
    {
        model.Layout = ScreenLayouts.Normalise(model.Layout);
        ScreenLayouts.Tidy(model.Layout);
        return model;
    }

    public override async Task CloseAsync()
    {
        // Cancel puts the saved layout back on the screen.
        await ClearDraftAsync();

        await base.CloseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await ClearDraftAsync();
        GC.SuppressFinalize(this);
    }

    private async Task ClearDraftAsync()
    {
        if (!_showingDraft) return;

        _showingDraft = false;
        await Drafts.ClearAsync();
    }

    /// <summary>Nothing to do: an EventCallback re-renders this dialog, which redraws every section
    /// reading the layout (the marquee's content shows once the layout places it).</summary>
    private static void RedrawSections()
    {
    }

    public record DialogRequest : EditDialogRequest<Venue>
    {
        public DialogRequest(Venue? value, Func<Venue?, Task> onSave, Action? onCancel, Action onClose) : base(value, onSave, onCancel, onClose)
        {
        }
    }
}
