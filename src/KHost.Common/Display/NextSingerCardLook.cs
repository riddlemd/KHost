using KHost.Abstractions.Models;

namespace KHost.Common.Display;

/// <summary>How a venue asks a display to draw the "Up next" card, beyond its colours: each choice
/// as the lowercase word a screen page reads.</summary>
public sealed record NextSingerCardLook
{
    /// <summary>The panel's opacity before any venue sets one.</summary>
    public const int DefaultPanelOpacity = 62;

    /// <inheritdoc cref="Venue.VenueSettings.NextSingerPanelOpacity"/>
    public int PanelOpacity { get; init; } = DefaultPanelOpacity;

    /// <summary>off, light or strong.</summary>
    public string PanelBlur { get; init; } = "off";

    /// <summary>none, thin or thick.</summary>
    public string PanelEdge { get; init; } = "none";

    /// <summary>none, outline, shadow or glow.</summary>
    public string WordEdge { get; init; } = "none";

    /// <inheritdoc cref="Venue.VenueSettings.NextSingerFullStrengthLines"/>
    public bool FullStrengthLines { get; init; }

    /// <summary>small, medium or large.</summary>
    public string NameSize { get; init; } = "medium";

    /// <summary>The look the venue's settings describe; the card as it always was where none is set.</summary>
    public static NextSingerCardLook Resolve(Venue.VenueSettings? settings) => settings is null
        ? new NextSingerCardLook()
        : new NextSingerCardLook
        {
            PanelOpacity = Math.Clamp(settings.NextSingerPanelOpacity ?? DefaultPanelOpacity, 0, 100),
            PanelBlur = Word(settings.NextSingerPanelBlur, NextSingerPanelBlur.Off),
            PanelEdge = Word(settings.NextSingerPanelEdge, NextSingerPanelEdge.None),
            WordEdge = Word(settings.NextSingerWordEdge, NextSingerWordEdge.None),
            FullStrengthLines = settings.NextSingerFullStrengthLines,
            NameSize = Word(settings.NextSingerNameSize, NextSingerNameSize.Medium),
        };

    // A number naming no choice (a hand-edited database) draws as the card's own.
    private static string Word<TEnum>(TEnum value, TEnum fallback) where TEnum : struct, Enum
        => (Enum.IsDefined(value) ? value : fallback).ToString().ToLowerInvariant();
}
