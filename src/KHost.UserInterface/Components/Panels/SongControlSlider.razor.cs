namespace KHost.UserInterface.Components.Panels;

public partial class SongControlSlider
{
    /// <summary>Painted from custom properties, since the span is a value, not a stylesheet state.</summary>
    private string FillStyle => FormattableString.Invariant(
        $"--from-frac:{Span.From:F4};--to-frac:{Span.To:F4};--fill:{Span.Colour}");
}
