using KHost.Abstractions.Services;

namespace KHost.Domain.Services.Plugins;

/// <summary>Ties a plugin's page handler to its id, since the container tracks no owner otherwise.</summary>
public sealed record PluginPageBinding(string PluginId, IPluginPageHandler Handler);
