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
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KHost.UserInterface.Components.Dialogs;

/// <remarks>With a host picked, the form shows tonight's values (the venue with the host's settings
/// on) and Save is split. The main half stores the changed rows as the host's own, with what they
/// kept; the menu's "Save to" stores the changed rows on the venue and drops the host's value from
/// each, so either way tonight shows what was saved. The venue's own fields (name, Enabled, notes)
/// only ever go to the venue.</remarks>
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
    [Inject] private IVenuesService Venues { get; set; } = default!;

    private bool _isNew;

    // The model the form is bound to: the venue's settings, or with a host picked tonight's.
    private EditVenueModel _model = new();

    // The venue's own model as the dialog opened, with a host picked: what "Save to" the venue
    // starts from, so rows nobody changed keep the venue's values rather than the host's.
    private NewVenueDefaults _defaults = default!;
    private NameTakenMessage _nameTaken = default!;

    // pageSize 0 falls back to the repository's 50 and would miss venues past it.
    private const int AllVenues = 1000;
    private HostSelection? _host;
    private HostOverrideContext? _overrides;

    // Whether the screen is showing this dialog's unsaved layout. Held here rather than in the
    // section, since however the dialog goes (Save, Cancel, the X, torn down) the draft goes with it.
    private bool _showingDraft;

    // Set by a refused save and acted on once the messages are on the page: they are not until the
    // render that follows it.
    private bool _revealErrors;

    private IReadOnlyList<VisualisationPlaylist> _visualisationPlaylists = [];

    /// <summary>One area down the left: its key, title, icon and its titled sections, top to bottom
    /// (the jumps under it while it is shown).</summary>
    internal sealed record Area(string Key, string Title, string Icon, IReadOnlyList<string> Sections);

    internal static readonly IReadOnlyList<Area> Areas =
    [
        new("venue", "Venue", "geo-alt-fill", []),
        new("screen", "Screen", "display", ["Theme", "Colors", "Layout", "Backgrounds", "Marquee", "Lyric progress", "QR codes", "“Up next” card"]),
        new("songs", "Songs & music", "music-note-beamed", ["Playback", "Lyrics", "Break music", "Ads"]),
        new("queue", "Queue & singers", "people-fill", ["Rotation", "Limits", "Duplicate songs", "Showing the queue", "Closing", "Singers & guests"]),
        new("dashboard", "Hosting dashboard", "sliders", []),
    ];

    // The area shown; the name is what a host opens the dialog for, so it opens on the venue.
    private string _area = "venue";

    // With a host picked: how many of the host's own settings each area holds.
    private readonly Dictionary<string, int> _areaCounts = [];

    private async Task ShowAreaAsync(string key)
    {
        _area = key;
        await JS.InvokeVoidAsync("scrollToTop", $".{_rootClassName}__pane");
    }

    private Task JumpToAsync(string section)
        => JS.InvokeVoidAsync("scrollToStart", "#" + VenueSettingsSection.IdFor(section)).AsTask();

    private void AreaCountChanged(string key, int count)
    {
        if (_areaCounts.GetValueOrDefault(key) == count)
            return;

        _areaCounts[key] = count;
        _ = InvokeAsync(StateHasChanged);
    }

    private string AreaCountText(int count)
        => count == 1 ? $"1 setting here is {_host!.Name}'s own" : $"{count} settings here are {_host!.Name}'s own";

    // DialogHost keys every dialog by request id, so a fresh instance is created per open; this
    // runs exactly once with Venue already bound.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_revealErrors)
            return;

        _revealErrors = false;
        await JS.InvokeVoidAsync("showVenueErrors", $".{_rootClassName}");
    }

    private string Title => _isNew ? "Add Venue" : "Edit Venue";

    protected override async Task OnInitializedAsync()
    {
        _isNew = Venue is null;
        var defaults = _defaults = NewVenueDefaults.From(AppSettings.Current);
        _model = EditVenueModel.From(Venue, defaults);
        EditContext = new EditContext(_model);

        if (Venue is { } venue && Hosts.Selected is { } host)
        {
            _host = host;
            _model = Tidied(EditVenueModel.From(WithHostSettings(venue, host), defaults));
            EditContext = new EditContext(_model);
            _overrides = new HostOverrideContext(host.Name, host.Keys, () => _model,
                Tidied(EditVenueModel.From(WithHostSettings(venue, host), defaults)),
                () => Tidied(EditVenueModel.From(venue, defaults)), StateHasChanged);
        }

        _nameTaken = new NameTakenMessage(EditContext, () => _model.Name);

        // Read when the dialog opens, not held, since a new playlist would be missing.
        _visualisationPlaylists = await VisualisationPlaylists.ReadAllWithoutEntriesAsync();
    }

    protected override void OnInvalidSubmit() => _revealErrors = true;

    /// <summary>The split Save's main half (and Enter, and Esc's Save): with a host picked, theirs.</summary>
    protected override Task SaveAsync() => _overrides is null ? SaveVenueAsync(_model) : SaveForHostAsync();

    /// <summary>The split Save's "Save to" the venue.</summary>
    private async Task SaveToVenueAsync()
    {
        if (!EditContext.Validate())
        {
            OnInvalidSubmit();
            return;
        }

        var (host, overrides) = (_host!, _overrides!);

        // The venue as it was, with every changed row and the venue's own fields as now set.
        var venueModel = VenueAsOpened();
        foreach (var field in overrides.ChangedFields().Concat(VenueOwnFields))
            Copy(field, _model, venueModel);

        if (!await SaveVenueAsync(venueModel))
            return;

        // The host loses each changed row (so tonight shows what was saved) and each dropped one.
        var kept = host.Keys.Where(key => !EditVenueModel.SettingsKeys.Values.Contains(key) || overrides.KeepsSaved(key))
            .Except(overrides.ChangedKeys())
            .ToList();
        if (kept.Count == host.Keys.Count())
            return;

        var own = new JsonObject();
        foreach (var key in kept)
            own[key] = host.Overrides[key]?.DeepClone();
        await Hosts.SaveOverridesAsync(host.Id, own);
    }

    /// <summary>Stores <paramref name="model"/> as the venue; false when the store refused it.</summary>
    private async Task<bool> SaveVenueAsync(EditVenueModel model)
    {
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

        model.ApplyTo(venue);

        // Every save path comes through here, so each asks before anything is stored.
        if (_nameTaken.Show(await NameTakenAsync(venue)))
        {
            OnInvalidSubmit();
            return false;
        }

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
            return false;
        }

        // After the save, so the screen goes from the draft straight to the same layout saved.
        await ClearDraftAsync();
        return true;
    }

    /// <summary>Only the host's own settings: kept as saved, or as now set where changed or new. The
    /// venue is written only when its own fields (name, Enabled, notes) changed, and then with its
    /// own settings as they were.</summary>
    private async Task SaveForHostAsync()
    {
        var (host, overrides, venue) = (_host!, _overrides!, Venue!);

        // The caller is handed the venue to store only when its own fields changed; else null.
        var opened = VenueAsOpened();
        var venueChanged = VenueOwnFields.Any(field => !Same(field, _model, opened));
        if (venueChanged)
        {
            var venueModel = VenueAsOpened();
            foreach (var field in VenueOwnFields)
                Copy(field, _model, venueModel);

            if (!await SaveVenueAsync(venueModel))
                return;
        }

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
        if (!venueChanged)
            await OnSave.InvokeAsync(null!);
    }

    /// <summary>Another venue's name, exactly as typed (the store's rule: names differing only in case
    /// are different venues); null when free.</summary>
    private async Task<string?> NameTakenAsync(Venue venue)
    {
        var venues = await Venues.ReadAllAsync(1, AllVenues);
        return venues.Items.Any(v => v.Id != venue.Id && v.Name == venue.Name)
            ? $"There is already a venue called “{venue.Name}”."
            : null;
    }

    /// <summary>A new copy of the venue as the dialog opened on it, for one save to fill in.</summary>
    /// <remarks>Never the held one: a save the store refuses (a taken name) would leave its rows in
    /// it, and the next save, the other way, would carry them into the venue.</remarks>
    private EditVenueModel VenueAsOpened() => EditVenueModel.From(Venue!, _defaults);

    /// <summary>The fields that are the venue's alone, never a host's: every field not a setting.</summary>
    private static readonly IReadOnlyList<string> VenueOwnFields = [.. typeof(EditVenueModel).GetProperties()
        .Where(p => p.CanRead && p.CanWrite && !EditVenueModel.SettingsKeys.ContainsKey(p.Name))
        .Select(p => p.Name)];

    private static void Copy(string field, EditVenueModel from, EditVenueModel to)
    {
        var property = typeof(EditVenueModel).GetProperty(field)!;
        property.SetValue(to, property.GetValue(from));
    }

    private static bool Same(string field, EditVenueModel a, EditVenueModel b)
    {
        var property = typeof(EditVenueModel).GetProperty(field)!;
        return JsonSerializer.Serialize(property.GetValue(a)) == JsonSerializer.Serialize(property.GetValue(b));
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
