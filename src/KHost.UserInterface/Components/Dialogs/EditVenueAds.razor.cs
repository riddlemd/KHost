using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Ads" section: which playlist fills the gap after a performance.</summary>
public partial class EditVenueAds
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [Inject] private IMediaPoolService MediaPools { get; set; } = default!;

    private IReadOnlyList<MediaPool> _adPools = [];

    /// <summary>Read when the dialog opens, not held, since a new playlist would be missing.</summary>
    protected override async Task OnInitializedAsync()
    {
        // Null venue id: a playlist belongs to every venue unless it was scoped to one, and this
        // dialog may be editing a venue that is not the one currently selected.
        _adPools = await MediaPools.ReadAllWithoutEntriesAsync(PoolPurpose.Ads, venueId: null);

        // The field reads "none" over an id that resolves to nothing; saving must agree with it.
        if (!_adPools.Any(pool => pool.Id == Model.AdPoolId))
            Model.AdPoolId = null;
    }
}
