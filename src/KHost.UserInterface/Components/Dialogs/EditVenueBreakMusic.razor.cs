using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Break music" section: what plays between singers. The card naming
/// it on screen is placed in the Screen area's Layout section.</summary>
public partial class EditVenueBreakMusic
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [Inject] private IMediaPoolService MediaPools { get; set; } = default!;
    [Inject] private IBreakMusicService BreakMusic { get; set; } = default!;

    private IReadOnlyList<MediaPool> _breakMusicPools = [];

    /// <summary>Whether break music comes from this host's own playlists, the one mode a venue
    /// still picks something for.</summary>
    private bool UsesLocalPlaylists
        => BreakMusic.ActiveProvider is { } active && ReferenceEquals(active, BreakMusic.LibraryProvider);

    /// <summary>Read when the dialog opens, not held, since a new playlist would be missing.</summary>
    protected override async Task OnInitializedAsync()
    {
        // Null venue id: a playlist belongs to every venue unless it was scoped to one, and this
        // dialog may be editing a venue that is not the one currently selected.
        _breakMusicPools = await MediaPools.ReadAllWithoutEntriesAsync(PoolPurpose.BreakMusic, venueId: null);

        // The field reads "none" over an id that resolves to nothing; saving must agree with it.
        if (!_breakMusicPools.Any(pool => pool.Id == Model.BreakMusicPoolId))
            Model.BreakMusicPoolId = null;
    }

    private static string FadeLabel(double seconds) => seconds switch
    {
        0 => "No fade",
        1 => "1 second",
        _ => $"{seconds:0.#} seconds",
    };
}
