using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's queue sections (Rotation, Limits, Duplicate songs, Showing the queue,
/// Closing) in the "Queue &amp; singers" area, including the rotation strategy dialog it opens: that
/// dialog edits <see cref="EditVenueModel.QueueRotation"/> in place, so it belongs with the section
/// that offers it rather than back up at the top-level dialog.</summary>
public partial class EditVenueQueueBehaviour
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [CascadingParameter] public EditContext? EditContext { get; set; }

    private bool _rotationDialogOpen;

    private void CloseRotationDialog() => _rotationDialogOpen = false;

    /// <summary>One choice per step a host can pick: kind and places folded into a single select.</summary>
    internal static readonly IReadOnlyList<(string Value, string Text)> StepChoices =
    [
        .. EditVenueModel.SkipStepPlacesOptions.Select(places => Choice(new SkipStep { Kind = SkipStepKind.Places, Places = places })),
        .. new[] { SkipStepKind.BehindFirstWhoHasNotSung, SkipStepKind.ToEnd, SkipStepKind.Remove }
            .Select(kind => Choice(new SkipStep { Kind = kind })),
    ];

    private static (string Value, string Text) Choice(SkipStep step) => (ChoiceOf(step), SkipText.Of(step));

    internal static string ChoiceOf(SkipStep step)
        => step.Kind == SkipStepKind.Places ? $"places-{step.Places}" : step.Kind.ToString();

    internal static SkipStep? StepOf(string? choice)
    {
        if (choice is null) return null;
        if (choice.StartsWith("places-", StringComparison.Ordinal) && int.TryParse(choice["places-".Length..], out var places))
            return new SkipStep { Kind = SkipStepKind.Places, Places = Math.Clamp(places, 1, 5) };
        return Enum.TryParse<SkipStepKind>(choice, out var kind) && Enum.IsDefined(kind) && kind != SkipStepKind.Places
            ? new SkipStep { Kind = kind }
            : null;
    }

    private static string SkipStepLabel(int index) => $"{Domain.Services.NightLog.NightLogText.Ordinal(index + 1)} skip";

    private void SetStep(int index, string? choice)
    {
        if (StepOf(choice) is not { } step || index >= Model.SkipSteps.Count) return;

        Model.SkipSteps[index] = step;
        Changed();
    }

    /// <summary>A new step starts as a copy of the last, which is what a skip past the end did anyway.</summary>
    private void AddStep()
    {
        Model.SkipSteps.Add(Model.SkipSteps.Count > 0 ? Model.SkipSteps[^1].Clone() : new SkipStep { Kind = SkipStepKind.ToEnd });
        Changed();
    }

    private void RemoveStep(int index)
    {
        // A venue keeps at least one step; the button is disabled too.
        if (Model.SkipSteps.Count <= 1 || index >= Model.SkipSteps.Count) return;

        Model.SkipSteps.RemoveAt(index);
        Changed();
    }

    private void Changed() => EditContext?.NotifyFieldChanged(new FieldIdentifier(Model, nameof(EditVenueModel.SkipSteps)));
}
