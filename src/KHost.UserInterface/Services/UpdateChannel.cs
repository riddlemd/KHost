namespace KHost.UserInterface.Services;

/// <summary>Which releases this copy updates to (App Settings → Updates → Update channel).</summary>
public enum UpdateChannel
{
    /// <summary>The releases everyone gets.</summary>
    Stable = 0,

    /// <summary>Test builds as well (GitHub prereleases, versions like 2.4.0-beta.1), before everyone gets them.</summary>
    Test = 1,
}
