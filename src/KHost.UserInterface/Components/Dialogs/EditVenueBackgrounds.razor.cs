using KHost.Abstractions.Models;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Backgrounds" section (Screen area): the placeholder image, the
/// visualization playlist drawn under a song's words, and what the screen shows while nothing plays.</summary>
public partial class EditVenueBackgrounds
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    /// <summary>Read by the dialog as it opens, so a playlist made since shows.</summary>
    [Parameter] public IReadOnlyList<VisualisationPlaylist> VisualisationPlaylists { get; set; } = [];

    [CascadingParameter] public EditContext? EditContext { get; set; }

    // Told to the form, so the previews draw the venue's new picture.
    private void PickImage(Guid? id)
    {
        Model.BrandingImageMediaId = id;
        EditContext.NotifyChanged(nameof(EditVenueModel.BrandingImageMediaId));
    }

    private void PickScaling(ImageScaling? scaling)
    {
        Model.BrandingImageScaling = scaling;
        EditContext.NotifyChanged(nameof(EditVenueModel.BrandingImageScaling));
    }
}
