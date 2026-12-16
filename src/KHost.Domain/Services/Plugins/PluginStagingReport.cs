namespace KHost.Domain.Services.Plugins;

/// <summary>What <see cref="IPluginStagingArea.ApplyPending"/> did besides the plain installs and
/// removals (leftovers cleared, copies put back), kept until there is a logger to tell.</summary>
internal sealed record PluginStagingReport(IReadOnlyList<string> Notes);
