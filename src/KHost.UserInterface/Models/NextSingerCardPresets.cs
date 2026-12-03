using KHost.Abstractions.Models;
using KHost.Common.Display;

namespace KHost.UserInterface.Models;

/// <summary>Ready-made looks for the "Up next" card, each setting every style choice at once.</summary>
/// <remarks>Colours are left alone: a preset changes how the card is drawn, never which colours the
/// venue's theme gave it.</remarks>
public sealed record NextSingerCardPreset(
    string Name,
    string Description,
    int PanelOpacity,
    NextSingerPanelBlur PanelBlur,
    NextSingerPanelEdge PanelEdge,
    NextSingerWordEdge WordEdge,
    bool FullStrengthLines,
    NextSingerNameSize NameSize)
{
    /// <summary>Writes this look onto <paramref name="model"/>.</summary>
    public void ApplyTo(EditVenueModel model)
    {
        model.NextSingerPanelOpacity = PanelOpacity;
        model.NextSingerPanelBlur = PanelBlur;
        model.NextSingerPanelEdge = PanelEdge;
        model.NextSingerWordEdge = WordEdge;
        model.NextSingerFullStrengthLines = FullStrengthLines;
        model.NextSingerNameSize = NameSize;
    }
}

public static class NextSingerCardPresets
{
    /// <summary>The panel opacities the setting offers; the card's own 62 among them.</summary>
    public static readonly IReadOnlyList<int> OpacityChoices = [0, 25, 40, 50, NextSingerCardLook.DefaultPanelOpacity, 75, 85, 92, 100];

    public static readonly IReadOnlyList<NextSingerCardPreset> All =
    [
        new("Default", "The card as it has always been drawn",
            NextSingerCardLook.DefaultPanelOpacity, NextSingerPanelBlur.Off, NextSingerPanelEdge.None, NextSingerWordEdge.None, false, NextSingerNameSize.Medium),
        new("Solid panel", "A nearly solid panel and unfaded lines: reads on any picture",
            92, NextSingerPanelBlur.Off, NextSingerPanelEdge.None, NextSingerWordEdge.None, true, NextSingerNameSize.Medium),
        new("Outlined words", "No panel; every word outlined, the name large",
            0, NextSingerPanelBlur.Off, NextSingerPanelEdge.None, NextSingerWordEdge.Outline, true, NextSingerNameSize.Large),
        new("Soft shadow", "A lighter panel with a shadow under every word",
            40, NextSingerPanelBlur.Off, NextSingerPanelEdge.None, NextSingerWordEdge.Shadow, true, NextSingerNameSize.Medium),
        new("Frosted", "A blurred panel with a thin edge",
            50, NextSingerPanelBlur.Strong, NextSingerPanelEdge.Thin, NextSingerWordEdge.None, true, NextSingerNameSize.Medium),
        new("High contrast", "A solid panel, a thick edge and outlined words, the name large",
            100, NextSingerPanelBlur.Off, NextSingerPanelEdge.Thick, NextSingerWordEdge.Outline, true, NextSingerNameSize.Large),
    ];
}
