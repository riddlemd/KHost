using KHost.Abstractions.Models.Plugins;

namespace KHost.Domain.Services.Plugins;

/// <summary>Finds a plugin's pages and hands their API calls to the plugin, by plugin id.</summary>
/// <remarks>Host-only: what the page endpoints and the console call. A plugin implements
/// <see cref="KHost.Abstractions.Services.IPluginPageHandler"/>, never this. A singleton, callable from any
/// thread; announces nothing.</remarks>
public interface IPluginPageService
{
    /// <summary>The page to serve, or null when the plugin is not loaded or declares no such page (or the page
    /// failed discovery's checks).</summary>
    PluginPage? Find(string pluginId, string key);

    /// <summary>Every page of every loaded plugin, in manifest order.</summary>
    IReadOnlyList<PluginPage> PagesFor(string pluginId);

    /// <summary>Hands one call to the plugin's page handler; null when the plugin has none.</summary>
    /// <remarks>Whatever the handler throws is passed on to the caller, and a handler answering null throws
    /// <see cref="InvalidOperationException"/>.</remarks>
    Task<PluginPageResponse?> HandleAsync(string pluginId, PluginPageRequest request, CancellationToken cancellationToken = default);
}
