using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Playback" and "Lyrics" sections (Songs &amp; music area): how a song
/// stops, its backing level, and its words on this room's screen.</summary>
public partial class EditVenuePlayback
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [CascadingParameter] public EditContext? EditContext { get; set; }

    private void SetStopFade(double seconds)
    {
        Model.StopFadeSeconds = seconds;
        EditContext.NotifyChanged(nameof(EditVenueModel.StopFadeSeconds));
    }

    private void SetOutroStop(int seconds)
    {
        Model.OutroStopSeconds = seconds;
        EditContext.NotifyChanged(nameof(EditVenueModel.OutroStopSeconds));
    }

    private static string OutroStopLabel(int seconds)
        => seconds == 0 ? "Off" : seconds == 1 ? "1 second after" : $"{seconds} seconds after";

    private static string StopFadeLabel(double seconds)
        => seconds == 0 ? "No fade" : seconds == 1 ? "1 second" : $"{seconds:0.#} seconds";
}
