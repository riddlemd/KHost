namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>What the Plugins Manager's search box and its two dropdowns match on. Both tabs use it,
/// so the Installed and Available lists narrow the same way.</summary>
internal static class PluginListFilter
{
    public const string Running = "Running";
    public const string Off = "Off";
    public const string NeedsRestart = "Needs restart";
    public const string Problem = "Problem";

    public const string NotInstalled = "Not installed";
    public const string UpdateAvailable = "Update available";
    public const string Installed = "Installed";
    public const string InProgress = "In progress";
    public const string CannotInstall = "Can't install";

    /// <summary>The Installed tab's status choices, in the order the dropdown lists them.</summary>
    public static readonly IReadOnlyList<string> InstalledStatuses = [Running, Off, NeedsRestart, Problem];

    /// <summary>The Available tab's status choices, in the order the dropdown lists them.</summary>
    public static readonly IReadOnlyList<string> AvailableStatuses = [NotInstalled, UpdateAvailable, Installed, InProgress, CannotInstall];

    /// <summary>True when the query is blank or any field contains it, ignoring case.</summary>
    public static bool MatchesQuery(string? query, params string?[] fields)
    {
        var trimmed = query?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return true;

        return fields.Any(f => f is not null && f.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>True when no type is picked or the plugin declares that type.</summary>
    public static bool MatchesType(string? type, IEnumerable<string> capabilities)
        => string.IsNullOrEmpty(type) || capabilities.Contains(type, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every type the listed plugins declare, once each, sorted by name.</summary>
    public static IReadOnlyList<string> TypesOf(IEnumerable<IEnumerable<string>> capabilities)
        => capabilities.SelectMany(c => c)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>An Installed row's status choice. A row marked for removal waits on a restart too.</summary>
    public static string InstalledStatusOf(PluginsManagerPage.RowState state, bool pendingRemoval) => pendingRemoval
        ? NeedsRestart
        : state switch
        {
            PluginsManagerPage.RowState.Running => Running,
            PluginsManagerPage.RowState.RestartToLoad or PluginsManagerPage.RowState.RestartToUnload => NeedsRestart,
            PluginsManagerPage.RowState.Failed or PluginsManagerPage.RowState.Incompatible => Problem,
            _ => Off,
        };

    /// <summary>An Available row's status choice.</summary>
    public static string AvailableStatusOf(AvailablePluginsTab.AvailableState state) => state switch
    {
        AvailablePluginsTab.AvailableState.Installable => NotInstalled,
        AvailablePluginsTab.AvailableState.UpdateAvailable => UpdateAvailable,
        AvailablePluginsTab.AvailableState.Installed => Installed,
        AvailablePluginsTab.AvailableState.Incompatible or AvailablePluginsTab.AvailableState.Unverified => CannotInstall,
        _ => InProgress,
    };

    /// <summary>True when no status is picked or the row's status is the one picked.</summary>
    public static bool MatchesStatus(string? picked, string status)
        => string.IsNullOrEmpty(picked) || string.Equals(picked, status, StringComparison.Ordinal);
}
