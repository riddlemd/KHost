using KHost.UserInterface.Models;
using KHost.Abstractions.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "General" section: the placeholder image.</summary>
public partial class EditVenueGeneral
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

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
