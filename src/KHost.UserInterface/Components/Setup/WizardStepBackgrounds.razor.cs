using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Setup;

/// <summary>Picks the shipped visualisation playlist the first venue starts on, before that venue is
/// made, and hands the choice to the setup page.</summary>
public partial class WizardStepBackgrounds
{
    [Inject] private IVisualiserPresetService Presets { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    /// <summary>The choice the step opens on.</summary>
    [Parameter] public VenueBackgrounds Choice { get; set; }

    /// <summary>Next: the choice made.</summary>
    [Parameter] public EventCallback<VenueBackgrounds> OnComplete { get; set; }

    private VenueBackgrounds _choice;
    private bool _isMoving;
    private bool _previewsSent;

    internal IReadOnlyList<BackgroundsOption> Options { get; private set; } = [];

    protected override void OnInitialized()
    {
        _choice = Choice;

        var ambient = Presets.ReadAll()
            .Where(p => p.Source == VisualiserPresetSource.BuiltIn && p.Name.StartsWith("ambient-", StringComparison.Ordinal))
            .ToList();
        string[] TitlesOf(bool advanced) =>
            [.. ambient.Where(p => ShippedVisualisationPlaylists.AdvancedScenes.Contains(p.Name) == advanced).Select(p => p.Title ?? p.Name)];

        Options =
        [
            new(VenueBackgrounds.Basic, "Basic Backgrounds", "ambient-bokeh",
                "Simple shapes and designs, good for low end machines.", TitlesOf(false)),
            new(VenueBackgrounds.Advanced, "Advanced Backgrounds", "ambient-nebula",
                "Complex shader based designs, good for performant machines.", TitlesOf(true)),
        ];
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_previewsSent) return;
        _previewsSent = true;

        foreach (var option in Options)
        {
            var message = new
            {
                builtIn = option.PreviewScene,
                barCount = 32,
                colorScheme = "classic",
                color = VisualisationEntry.DefaultColor,
                brightness = 100,
                saturation = 100,
                sensitivity = 100,
            };

            try { await JS.InvokeVoidAsync("khVisualiserPreview.show", option.Frame, message); }
            catch (JSDisconnectedException) { return; }
        }
    }

    private async Task OnNextAsync()
    {
        // A double click reaches the server before the redraw; the second must not skip a step.
        if (_isMoving) return;
        _isMoving = true;

        try { await OnComplete.InvokeAsync(_choice); }
        finally { _isMoving = false; }
    }

    internal sealed class BackgroundsOption(
        VenueBackgrounds backgrounds, string title, string previewScene, string description, IReadOnlyList<string> scenes)
    {
        public VenueBackgrounds Backgrounds { get; } = backgrounds;
        public string Title { get; } = title;
        public string PreviewScene { get; } = previewScene;
        public string Description { get; } = description;
        public IReadOnlyList<string> Scenes { get; } = scenes;
        public ElementReference Frame { get; set; }
    }
}
