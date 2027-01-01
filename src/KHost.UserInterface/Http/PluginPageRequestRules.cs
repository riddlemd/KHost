namespace KHost.UserInterface.Http;

/// <summary>Who may load a plugin's page and call its API. These are the first localhost endpoints that change
/// state, and any website open in a browser on this machine can send a request to localhost that passes
/// <see cref="LanAccessPolicy"/>: so the API asks for the page's own token in a header of its own (which also
/// makes a browser ask first, a preflight the host never answers) and refuses what the browser says came from
/// another site.</summary>
internal static class PluginPageRequestRules
{
    /// <summary>The header a page sends its token in (page-kit.js's <c>khost.api</c> adds it).</summary>
    internal const string TokenHeader = "X-KHost-Page-Token";

    /// <summary>The largest body a page may send its plugin.</summary>
    internal const int MaxBodyBytes = 1024 * 1024;

    /// <summary>The methods a page may call its API with; anything else (a preflight's OPTIONS included) is
    /// refused without a word of CORS.</summary>
    internal static readonly string[] ApiMethods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    /// <summary>Whether an API call is the page's own: the browser says it came from the same origin, or says
    /// nothing (an older browser, the window's own proxy, a tool on this machine; the token still decides).</summary>
    internal static bool IsFromThePage(string? secFetchSite)
        => string.IsNullOrEmpty(secFetchSite) || string.Equals(secFetchSite, "same-origin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a page's file may be served: as for the API, or opened by the person themselves
    /// (<c>none</c>: typed in the address bar, a bookmark), never from another site, another port of this
    /// machine included (<c>same-site</c>).</summary>
    internal static bool MayLoadPageFile(string? secFetchSite)
        => IsFromThePage(secFetchSite) || string.Equals(secFetchSite, "none", StringComparison.OrdinalIgnoreCase);
}
