using System.Globalization;
using System.Text.RegularExpressions;

namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>A KHost version as releases are tagged (<c>2.7.0</c>, <c>2.8.0-beta.1</c>), ordered by
/// semantic-version rules.</summary>
/// <remarks>A dev build's <c>git describe</c> version (<c>2.7.0-3-g1a2b3c4</c>) reads as the release it
/// was built on: it holds everything that release does, so what's new up to there is what it shows.</remarks>
public readonly partial record struct ReleaseVersion(int Major, int Minor, int Patch, string? Prerelease)
    : IComparable<ReleaseVersion>
{
    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$")]
    private static partial Regex Shape();

    [GeneratedRegex(@"-\d+-g[0-9a-f]+$")]
    private static partial Regex GitDescribeSuffix();

    /// <summary>Reads a version or a release tag; build metadata (<c>+sha</c>) is ignored.</summary>
    public static bool TryParse(string? text, out ReleaseVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value[..plus];
        value = GitDescribeSuffix().Replace(value, "");

        var match = Shape().Match(value);
        if (!match.Success) return false;

        if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            return false;

        version = new ReleaseVersion(major, minor, patch,
            match.Groups[4].Success ? match.Groups[4].Value : null);
        return true;
    }

    public bool IsPrerelease => Prerelease is not null;

    public int CompareTo(ReleaseVersion other)
    {
        var core = Major.CompareTo(other.Major);
        if (core == 0) core = Minor.CompareTo(other.Minor);
        if (core == 0) core = Patch.CompareTo(other.Patch);
        if (core != 0) return core;

        // A release outranks every prerelease of itself.
        if (Prerelease is null || other.Prerelease is null)
            return (Prerelease is null).CompareTo(other.Prerelease is null);

        var mine = Prerelease.Split('.');
        var theirs = other.Prerelease.Split('.');
        for (var i = 0; i < Math.Min(mine.Length, theirs.Length); i++)
        {
            var a = mine[i];
            var b = theirs[i];
            var aNumber = int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var an);
            var bNumber = int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var bn);
            var part = (aNumber, bNumber) switch
            {
                (true, true) => an.CompareTo(bn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a, b),
            };
            if (part != 0) return part;
        }

        return mine.Length.CompareTo(theirs.Length);
    }

    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;

    public override string ToString()
        => Prerelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Prerelease}";
}
