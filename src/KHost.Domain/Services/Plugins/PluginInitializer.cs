using KHost.Abstractions.Models.Plugins;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.Plugins;

/// <summary>The second half of loading; discovery runs no plugin code, no container yet.</summary>
/// <remarks>This runs after and gives each entry point its one chance.</remarks>
internal sealed class PluginInitializer : IPluginInitializer
{
    private readonly ILogger<PluginInitializer> _logger;
    private readonly IEnumerable<LoadedPlugin> _plugins;
    private readonly PluginStagingReport? _stagingReport;

    public PluginInitializer(ILogger<PluginInitializer> logger, IEnumerable<LoadedPlugin> plugins, PluginStagingReport? stagingReport = null)
    {
        _logger = logger;
        _plugins = plugins;
        _stagingReport = stagingReport;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        foreach (var note in _stagingReport?.Notes ?? [])
            _logger.LogWarning("{Note}", note);

        foreach (var plugin in _plugins)
        {
            try
            {
                await plugin.EntryPoint.InitializeAsync(plugin.Context, cancellationToken);
            }
            catch (Exception ex)
            {
                // Marked and logged, never rethrown: one plugin's bad setup must not be the reason
                // a venue cannot open the console. Its providers stay registered and may still work.
                _logger.LogError(ex, "Plugin '{Plugin}' failed to initialize", plugin.Discovered.DisplayName);

                plugin.Discovered.Status = PluginStatus.Errored;
                plugin.Discovered.Error = $"Initialization failed: {ex.Message}";
            }
        }
    }
}
