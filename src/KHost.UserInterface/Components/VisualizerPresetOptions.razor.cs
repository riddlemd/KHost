using KHost.Abstractions.Models;
using KHost.Domain.Services.Visualizations;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>A select's options for every preset, the built-in analyzers then the ambient scenes then
/// the retro effects then shipped then imported, valued by <see cref="VisualizationLookEditor.PresetKey"/>.</summary>
public partial class VisualizerPresetOptions
{
    [Parameter, EditorRequired] public IReadOnlyList<VisualiserPreset> Presets { get; set; } = [];

    private IEnumerable<VisualiserPreset> Analyzers
        => Presets.Where(p => p.Source == VisualiserPresetSource.BuiltIn
            && !VisualizerPresetService.IsAmbient(p.Source, p.Name) && !VisualizerPresetService.IsRetro(p.Source, p.Name));

    private IEnumerable<VisualiserPreset> Ambient
        => Presets.Where(p => VisualizerPresetService.IsAmbient(p.Source, p.Name));

    private IEnumerable<VisualiserPreset> Retro
        => Presets.Where(p => VisualizerPresetService.IsRetro(p.Source, p.Name));
}
