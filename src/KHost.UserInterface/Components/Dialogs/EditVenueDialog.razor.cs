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
    [Inject] private IHostsService Hosts { get; set; } = default!;

    private bool _isNew;

    // The model the form is bound to: the venue's settings, or with a host picked tonight's.
    private EditVenueModel _model = new();

    // The venue's own model as the dialog opened, with a host picked: what "Save to" the venue
    // starts from, so rows nobody changed keep the venue's values rather than the host's.
    private NewVenueDefaults _defaults = default!;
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
        new("songs", "Songs & music", "music-note-beamed", ["Playback", "Lyrics", "Word filter", "Break music", "Ads"]),
        new("queue", "Queue & singers", "people-fill", ["Rotation", "Limits", "Duplicate songs", "Showing the queue", "Closing", "Singers & guests"]),
        new("dashboard", "Hosting dashboard", "sliders", []),
    ];

    // The area shown; the name is what a host opens the dialog for, so it opens on the venue.
    private string _area = "venue";

    // With a host picked: how many of the host's own settings each area holds.
    private readonly Dictionary<string, int> _areaCounts = [];

    // settings-search.js lands them: with a search on, an area button goes to that area's matches,
    // and a jump to a section the search hid clears the search first.
    private async Task ShowAreaAsync(string key)
    {
        _area = key;
        await JS.InvokeVoidAsync("KHostSettingsSearch.showArea", $".{_rootClassName}__pane", $".kh-venue-area[data-area='{key}']");
    }

    private Task JumpToAsync(string section)
        => JS.InvokeVoidAsync("KHostSettingsSearch.jumpTo", "#" + VenueSettingsSection.IdFor(section)).AsTask();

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
                () => Tidied(EditVenueModel.From(venue, defaults)), DroppedAsync);
        }

        // Read when the dialog opens, not held, since a new playlist would be missing.
        _visualisationPlaylists = await VisualisationPlaylists.ReadAllWithoutEntriesAsync();
    }

    protected override void OnInvalidSubmit() => _revealErrors = true;

    /// <summary>After ↩ Venue's: redraw, and when the layout went back to the venue's while the draft
    /// shows on the room's screen, put the venue's layout there too, as any layout edit would.</summary>
    private async Task DroppedAsync(string field)
    {
        StateHasChanged();

        if (field == nameof(EditVenueModel.Layout) && _showingDraft && Venue is { } venue)
            await Drafts.ShowAsync(venue.Id, _model.Layout.Copy());
    }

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

        await SaveVenueAsync(venueModel);

        // The host loses each changed row (so tonight shows what was saved) and each dropped one;
        // whatever else they keep stays, as stored now.
        await Hosts.UpdateOverridesAsync(host.Id, [], released: [.. overrides.ChangedKeys(), .. overrides.DroppedKeys()]);
    }

    /// <summary>Stores <paramref name="model"/> as the venue. A refusal (a taken name) is left to throw,
    /// which ends the save: <see cref="EditDialogBase.RunSaveAsync"/> says it under the field.</summary>
    private async Task SaveVenueAsync(EditVenueModel model)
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

        await OnSave.InvokeAsync(venue);

        // After the save, so the screen goes from the draft straight to the same layout saved.
        await ClearDraftAsync();
    }

    /// <summary>The host's: each changed row becomes theirs. The venue is written only when its own
    /// fields (name, Enabled, notes) changed, and then with its own settings as they were.</summary>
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

            // A refusal (a taken name) stops here: nothing is saved for the host either.
            await SaveVenueAsync(venueModel);
        }

        // Each changed row becomes theirs and each dropped one follows the venue again; whatever else
        // they keep stays, as stored now (another console may have changed it meanwhile).
        var applied = WithHostSettings(venue, host);
        _model.ApplyTo(applied);
        await Hosts.UpdateOverridesAsync(host.Id, VenueSettingsOverrides.Pick(applied.Settings, overrides.ChangedKeys()),
            released: overrides.DroppedKeys());

        // Null: nothing for the caller to store. DialogHost closes after it.
        if (!venueChanged)
            await OnSave.InvokeAsync(null!);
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
