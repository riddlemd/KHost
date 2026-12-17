using KHost.Abstractions.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Setup;

/// <summary>Picks the image the first venue shows while nothing plays, and how it fills the screen,
/// before that venue is made, and hands both to the setup page.</summary>
public partial class WizardStepPlaceholderImage
{
    /// <summary>The image the step opens on; null for none.</summary>
    [Parameter] public Guid? MediaId { get; set; }

    /// <summary>How that image fills the screen; null for the image's own.</summary>
    [Parameter] public ImageScaling? Scaling { get; set; }

    /// <summary>Next: the image and scaling chosen. No image hands on no scaling either.</summary>
    [Parameter] public EventCallback<(Guid? MediaId, ImageScaling? Scaling)> OnComplete { get; set; }

    private Guid? _mediaId;
    private ImageScaling? _scaling;
    private bool _isMoving;

    protected override void OnInitialized()
    {
        _mediaId = MediaId;
        _scaling = Scaling;
    }

    private async Task OnNextAsync()
    {
        // A double click reaches the server before the redraw; the second must not skip a step.
        if (_isMoving) return;
        _isMoving = true;

        try
        {
            // A scaling with no image to scale would only surprise the venue if it later gets one.
            await OnComplete.InvokeAsync((_mediaId, _mediaId is null ? null : _scaling));
        }
        finally
        {
            _isMoving = false;
        }
    }
}
