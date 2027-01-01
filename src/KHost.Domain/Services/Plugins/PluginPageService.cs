using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;

namespace KHost.Domain.Services.Plugins;

/// <inheritdoc />
public sealed class PluginPageService : IPluginPageService
{
    private readonly IReadOnlyDictionary<string, IPluginPageHandler> _handlers;
    private readonly IPluginRegistry _registry;

    public PluginPageService(IEnumerable<PluginPageBinding> bindings, IPluginRegistry registry)
    {
        // One binding per id, as for buttons; grouped rather than thrown over if a plugin somehow had two.
        _handlers = bindings
            .GroupBy(binding => binding.PluginId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Handler, StringComparer.OrdinalIgnoreCase);
        _registry = registry;
    }

    public PluginPage? Find(string pluginId, string key)
        => PagesFor(pluginId).FirstOrDefault(page => string.Equals(page.Key, key, StringComparison.Ordinal));

    public IReadOnlyList<PluginPage> PagesFor(string pluginId)
        => _registry.Plugins.FirstOrDefault(plugin => plugin.Manifest is not null
                                                      && string.Equals(plugin.Id, pluginId, StringComparison.OrdinalIgnoreCase))
            is { Status: PluginStatus.Loaded } loaded
            ? loaded.Pages
            : [];

    public async Task<PluginPageResponse?> HandleAsync(string pluginId, PluginPageRequest request, CancellationToken cancellationToken = default)
    {
        if (!_handlers.TryGetValue(pluginId, out var handler)) return null;

        // A plugin compiled with nullable warnings off can still hand back null; that is a failure, not "no handler".
        return await handler.HandleAsync(request, cancellationToken)
               ?? throw new InvalidOperationException($"The page handler answered {request.Method} {request.Path} with nothing.");
    }
}
