namespace KHost.UserInterface.Models;

/// <summary>Where a control's coloured span starts and ends, as fractions of its travel.</summary>
/// <remarks>Shared by the slider and dial so the same value never reads two ways.</remarks>
public readonly record struct SongControlSpan(double From, double To, bool IsPositive, bool IsAtRest)
{
    /// <summary>Painted from where the control rests: zero for most, so the same arithmetic works for
    /// every control.</summary>
    /// <remarks>Middle of key/tempo travel; left edge of a voice's level that cannot go negative; the
    /// middle of the song volume, which rests at 100.</remarks>
    public static SongControlSpan For(int value, int min, int max, int rest = 0)
    {
        var travel = max - min == 0 ? 1 : max - min;

        double Fraction(double at) => (at - min) / travel;

        var restsAt = Fraction(rest);

        return value.CompareTo(rest) switch
        {
            0 => new SongControlSpan(restsAt, restsAt, false, true),
            > 0 => new SongControlSpan(restsAt, Fraction(value), true, false),
            _ => new SongControlSpan(Fraction(value), restsAt, false, false),
        };
    }

    /// <summary>Nothing at rest paints as transparent, not a zero-length coloured dash.</summary>
    /// <remarks>A round line cap draws a dot even on a zero-length dash.</remarks>
    public string Colour => IsAtRest
        ? "transparent"
        : IsPositive ? "var(--kh-success)" : "var(--kh-danger)";

    public string ValueClass => IsAtRest
        ? ""
        : IsPositive ? "kh-song-control__value--up" : "kh-song-control__value--down";
}
