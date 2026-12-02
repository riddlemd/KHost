using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace KHost.Domain.Services.Plugins;

public class PluginsService : BaseService, IPluginsService
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly IMessageBroker _broker;
    private readonly ICacheService _cache;
    private readonly IPluginRegistry _registry;
    private readonly PluginSettingsConfiguration _settings;

    public PluginsService(ILogger<PluginsService> logger, ICacheService cache, IPluginRegistry registry, IMessageBroker broker, PluginSettingsConfiguration settings)
        : base(logger)
    {
        _broker = broker;
        _cache = cache;
        _registry = registry;
        _settings = settings;
    }

    public IReadOnlyList<DiscoveredPlugin> Plugins => _registry.Plugins;

    public bool RestartRequired { get; private set; }

    public async Task<IReadOnlySet<string>> ReadEnabledIdsAsync()
    {
        var state = await LoadStateAsync();

        return state.EnabledPluginIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task SetEnabledAsync(string pluginId, bool enabled)
    {
        await MutateStateAsync(state =>
        {
            state.EnabledPluginIds.RemoveAll(id => string.Equals(id, pluginId, StringComparison.OrdinalIgnoreCase));

            if (enabled)
                state.EnabledPluginIds.Add(pluginId);
        });

        Logger.LogInformation("Plugin '{PluginId}' {State}; restart required", pluginId, enabled ? "enabled" : "disabled");
    }

    public async Task<Dictionary<string, JsonElement>> ReadSettingsAsync(string pluginId)
    {
        var state = await LoadStateAsync();

        return state.Settings.GetValueOrDefault(pluginId) ?? [];
    }

    public async Task SaveSettingsAsync(string pluginId, Dictionary<string, JsonElement> values)
    {
        // No restart: the plugin reads its settings through an IOptionsMonitor this reload moves.
        await MutateStateAsync(state => state.Settings[pluginId] = values, restart: false);

        _settings.SetSaved(pluginId, values);

        Logger.LogInformation("Settings saved for plugin '{PluginId}'", pluginId);
    }

    private async Task<PluginsState> LoadStateAsync()
        => (await _cache.LoadEntryAsync<PluginsState>(PluginsState.CacheKey)).Value ?? new PluginsState();

    /// <exception cref="KHostException">The saved state is there but cannot be read: saving over it
    /// would replace every plugin's settings with this one change, so nothing is written.</exception>
    private async Task MutateStateAsync(Action<PluginsState> mutate, bool restart = true)
    {
        await _lock.WaitAsync();

        try
        {
            var entry = await _cache.LoadEntryAsync<PluginsState>(PluginsState.CacheKey);
            if (entry.Status == CacheEntryStatus.Unreadable)
            {
                Logger.LogError(
                    "Refused to save plugin state: the saved plugins.json in the cache folder cannot be read, and saving would replace every plugin's settings. Repair or remove the file, then restart");

                throw new KHostException(
                    "KHost couldn't read its saved plugin settings, so it didn't save this change over them.",
                    "Repair or remove plugins.json in KHost's cache folder, then restart KHost.",
                    "KH-PLUGINS-STATE-UNREADABLE");
            }

            var state = entry.Value ?? new PluginsState();

            mutate(state);

            await _cache.SaveAsync(PluginsState.CacheKey, state);

            RestartRequired |= restart;
        }
        finally
        {
            _lock.Release();
        }

        _broker.Announce(new PluginsChanged());
    }
}
