using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Displays;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

public partial class EditVenueDialog : IAsyncDisposable
{
    private const string _rootClassName = "kh-venue-edit-dialog";

    [Parameter] public bool IsOpen { get; set; }
    [Parameter] public Venue? Venue { get; set; }

    [Parameter] public EventCallback<Venue> OnSave { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }

    [Inject] private IVisualisationPlaylistService VisualisationPlaylists { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private IScreenLayoutDraftService Drafts { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;

    private bool _isNew;
    private EditVenueModel _model = new();
    private EditContext _editContext = default!;

    // Whether the screen is showing this dialog's unsaved layout. Held here rather than in the
    // section, since however the dialog goes (Save, Cancel, the X, torn down) the draft goes with it.
    private bool _showingDraft;

    // Set by a refused save and acted on once the messages are on the page: they are not until the
    // render that follows it.
    private bool _revealErrors;

    private IReadOnlyList<VisualisationPlaylist> _visualisationPlaylists = [];
    private VisualisationPlaylist? _visualisationPlaylist;
    private string _visualisationPlaylistText = "";

    // DialogHost keys every dialog by request id, so a fresh instance is created per open; this
    // runs exactly once with Venue already bound.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_revealErrors)
            return;

        _revealErrors = false;
        await JS.InvokeVoidAsync("openSectionsWithErrors", ".kh-venue-settings");
    }

    protected override async Task OnInitializedAsync()
    {
        _isNew = Venue is null;
        _model = EditVenueModel.From(Venue, NewVenueDefaults.From(AppSettings.Current));
        _editContext = new EditContext(_model);

        // Read when the dialog opens, not held, since a new playlist would be missing.
        _visualisationPlaylists = await VisualisationPlaylists.ReadAllWithEntriesAsync();
        // The picker shows the chosen playlist's name itself, so the text needs no seeding.
        _visualisationPlaylist = _visualisationPlaylists.FirstOrDefault(p => p.Id == _model.VisualisationPlaylistId);
    }

    /// <summary>Clearing the field is how a venue goes back to black under the words.</summary>
    private void OnVisualisationPlaylistChanged(VisualisationPlaylist? playlist)
    {
        _visualisationPlaylist = playlist;
        _model.VisualisationPlaylistId = playlist?.Id;
    }

    private Task<IReadOnlyList<VisualisationPlaylist>> SearchVisualisationPlaylistsAsync(string term)
        => Task.FromResult<IReadOnlyList<VisualisationPlaylist>>(
            [.. _visualisationPlaylists.Where(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))]);

    private async Task SubmitAsync()
    {
        if (_editContext.Validate())
            await SaveAsync();
        else
            _revealErrors = true;
    }

    private void RevealErrors() => _revealErrors = true;


    private async Task SaveAsync()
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

    public async Task CloseAsync()
    {
        // Cancel puts the saved layout back on the screen.
        await ClearDraftAsync();

        IsOpen = false;

        await OnClose.InvokeAsync();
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
