using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

public partial class Scrim
{
    [Parameter] public bool IsOpen { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>Marks the dimmed area so a click on it closes the dialog inside, as Esc does.</summary>
    /// <remarks>The click itself is matched in shortcuts.js, which clicks the dialog's Esc target.</remarks>
    [Parameter] public bool CloseOnOutsideClick { get; set; }
}
