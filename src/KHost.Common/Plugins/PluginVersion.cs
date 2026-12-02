namespace KHost.Common.Plugins;

/// <summary>Compares plugin/catalog version strings; <c>PluginManifest.Version</c> is unformatted.</summary>
public static class PluginVersion
{
    /// <summary>The numeric part of a version; unparseable text becomes 0.0.0.0, sorting lowest.</summary>
    /// <remarks>SemVer pre-release/build suffixes are dropped, so 1.2.0-beta reads as 1.2.0; order
    /// versions with <see cref="Compare"/>, which keeps the prerelease. A single number (<c>2</c>)
    /// reads as that major version.</remarks>
    public static Version Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Version(0, 0, 0, 0);

        var trimmed = value.Trim().TrimStart('v', 'V');
        var cut = trimmed.IndexOfAny(['-', '+']);

        if (cut >= 0)
            trimmed = trimmed[..cut];

        // Version needs at least two parts.
        if (trimmed.Length > 0 && trimmed.All(char.IsAsciiDigit))
            trimmed += ".0";

        return Version.TryParse(trimmed, out var parsed) ? Normalize(parsed) : new Version(0, 0, 0, 0);
    }

    /// <summary>Orders two versions as semantic versioning does: by number, then a prerelease
    /// (<c>1.2.0-beta</c>) before the release of the same number; a build label (<c>+abc</c>) is
    /// ignored. Negative when <paramref name="left"/> is older.</summary>
    public static int Compare(string? left, string? right)
    {
        var byNumber = Parse(left).CompareTo(Parse(right));

        if (byNumber != 0)
            return byNumber;

        var leftLabel = PrereleaseOf(left);
        var rightLabel = PrereleaseOf(right);

        if (leftLabel is null || rightLabel is null)
            return (leftLabel is null).CompareTo(rightLabel is null);

        return ContractsVersion.ComparePrerelease(leftLabel, rightLabel);
    }

    /// <summary>True when candidate is strictly newer than installed, a release counting as newer
    /// than its own prerelease.</summary>
    public static bool IsNewer(string? candidate, string? installed) => Compare(candidate, installed) > 0;

    // Version treats absent components as -1, so "1.0" would otherwise not equal "1.0.0".
    private static Version Normalize(Version version)
        => new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    private static string? PrereleaseOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = value.Trim();
        var plus = text.IndexOf('+');

        if (plus >= 0)
            text = text[..plus];

        var dash = text.IndexOf('-');

        return dash >= 0 && dash < text.Length - 1 ? text[(dash + 1)..] : null;
    }
}
