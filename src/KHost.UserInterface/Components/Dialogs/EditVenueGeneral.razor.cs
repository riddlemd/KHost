using KHost.UserInterface.Models;
using KHost.Abstractions.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "General" section: the placeholder image, and what is true of the
/// room rather than of the computer (its night, its stop fade and outro stop, its backing level, its
/// screen's lyrics).</summary>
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

    // Fixed when the dialog opens: the venue's own cut-off, kept on offer whatever is picked since.
    private int? _storedMinutes;

    /// <summary>Every whole hour from midnight, plus the venue's cut-off when it sits between hours
    /// (carried from a hand-edited App Setting): an unmatched select value renders blank, and saving
    /// that would move it.</summary>
    private IReadOnlyList<int> NightEndsAtChoices
    {
        get
        {
            var hours = Enumerable.Range(0, 24).Select(hour => hour * 60).ToList();
            var stored = _storedMinutes ??= NightEndsAtMinutes;

            return hours.Contains(stored) ? hours : [.. hours.Append(stored).Order()];
        }
    }

    // In minutes from midnight: the select's values go through Convert.ChangeType, which has no TimeOnly.
    private int NightEndsAtMinutes => Model.NightEndsAt.Hour * 60 + Model.NightEndsAt.Minute;

    private void SetNightEndsAt(int minutes)
    {
        Model.NightEndsAt = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minutes));
        EditContext.NotifyChanged(nameof(EditVenueModel.NightEndsAt));
    }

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

    private static string NightEndsAtLabel(int minutes)
    {
        var (hour, minute) = (minutes / 60, minutes % 60);
        var twelveHour = hour % 12 == 0 ? 12 : hour % 12;

        return $"{twelveHour}:{minute:00} {(hour < 12 ? "am" : "pm")}";
    }
}
