using System.Globalization;

namespace KHost.UserInterface.Components.Panels;

public partial class SongControlDial
{
    private const double Radius = 26;
    private const double Size = 66;
    private const double Centre = Size / 2;

    private const double Circumference = 2 * Math.PI * Radius;

    /// <summary>Three quarters of the circle, leaving the bottom open the way a knob's throw is.</summary>
    private const double Travel = Circumference * 0.75;

    private static string Dashes(double length) => length.ToString("F2", CultureInfo.InvariantCulture);
}
