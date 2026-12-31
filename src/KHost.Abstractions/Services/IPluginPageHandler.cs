using KHost.Abstractions.Models.Plugins;

namespace KHost.Abstractions.Services;

/// <summary>Answers the calls a plugin's own pages (manifest <c>pages</c>) make to its API.</summary>
/// <remarks>An extension point, added in contracts 1.8.0: a plugin IMPLEMENTS it alongside the pages its
/// manifest declares, and the host reaches it by plugin id. The object is the plugin's one singleton across
/// every extension interface it implements, so a page sees the same session as the plugin's search or its
/// buttons. Called from any thread, once per call, possibly several at once.
/// <para>A page has no push channel in this version: one that shows live state polls its own API.</para>
/// </remarks>
[PluginExtensionPoint]
public interface IPluginPageHandler
{
    /// <summary>Answers one call from one of the plugin's pages.</summary>
    /// <param name="request">The call: which page, the method, the path after <c>api/</c>, the query and the
    /// body.</param>
    /// <param name="cancellationToken">Fires when the page gives up on the call (closed, reloaded).</param>
    /// <returns>The answer. A throw or a null is logged and the page gets a bare 500, with nothing of the
    /// exception in it, so report failures a page should show in the answer itself.</returns>
    Task<PluginPageResponse> HandleAsync(PluginPageRequest request, CancellationToken cancellationToken = default);
}
