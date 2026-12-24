using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Logos" section (Screen area): the venue's logo and the host's (the KJ
/// company's), each drawn small by its own screen component.</summary>
public partial class EditVenueLogos
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [CascadingParameter] public EditContext? EditContext { get; set; }

    // Told to the form, so the previews draw the new picture.
    private void PickVenueLogo(Guid? id)
    {
        Model.VenueLogoMediaId = id;
        EditContext.NotifyChanged(nameof(EditVenueModel.VenueLogoMediaId));
    }

    private void PickHostLogo(Guid? id)
    {
        Model.HostLogoMediaId = id;
        EditContext.NotifyChanged(nameof(EditVenueModel.HostLogoMediaId));
    }
}
