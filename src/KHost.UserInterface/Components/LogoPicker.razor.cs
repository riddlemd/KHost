using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>Picks a logo (a library picture, or Browse to add one) under its own label, with a
/// preview of the chosen picture. The placeholder image's editor without the scaling, since a logo
/// is drawn at its own shape.</summary>
public partial class LogoPicker
{
    /// <summary>What the row is called ("Venue logo").</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = "";

    /// <summary>The picked picture; null for none.</summary>
    [Parameter] public Guid? MediaId { get; set; }

    [Parameter] public EventCallback<Guid?> MediaIdChanged { get; set; }

    /// <summary>Drawn inside the label, after its words (the venue dialog's host tag).</summary>
    [Parameter] public RenderFragment? LabelExtra { get; set; }

    /// <summary>Prefixes the browse input's id, so two on a page stay apart.</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = "";

    private async Task OnPickedAsync(Guid? mediaId)
    {
        MediaId = mediaId;
        await MediaIdChanged.InvokeAsync(mediaId);
    }
}
