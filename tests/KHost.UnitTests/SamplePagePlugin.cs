using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.Domain.Services.Plugins;
using KHost.UnitTests.Domain.Services.Visualizations;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests;

/// <summary>The sample plugin in <c>tests/KHost.SamplePagePlugin</c>: one page (<c>counter</c>) that counts
/// through its own API. Installed the way a host would: its dll and a <c>.deps.json</c>, its manifest and its
/// page folder, in a plugin folder of its own.</summary>
public static class SamplePagePlugin
{
    public const string Id = "5a3e0000-0000-4000-8000-00000000a9e1";
    public const string PageKey = "counter";
    public const string EntryAssembly = "KHost.SamplePagePlugin.dll";

    /// <summary>Where the plugin's manifest and page live in the repository.</summary>
    public static string SourceFolder => Path.Combine(VisualizerPresetServiceTests.RepositoryRoot(), "tests", "KHost.SamplePagePlugin");

    /// <summary>Copies the plugin into <paramref name="pluginsDirectory"/>/<paramref name="folderName"/>.</summary>
    public static string InstallInto(string pluginsDirectory, string folderName = "sample-page")
    {
        var folder = Directory.CreateDirectory(Path.Combine(pluginsDirectory, folderName)).FullName;

        File.Copy(typeof(KHost.SamplePagePlugin.SampleCounterPage).Assembly.Location, Path.Combine(folder, EntryAssembly));
        File.WriteAllText(Path.Combine(folder, "KHost.SamplePagePlugin.deps.json"),
            PluginDepsJson.For(ContractsVersion.ThisHost.ToString(), "KHost.SamplePagePlugin"));
        File.Copy(Path.Combine(SourceFolder, PluginLoader.ManifestFileName), Path.Combine(folder, PluginLoader.ManifestFileName));

        var web = Directory.CreateDirectory(Path.Combine(folder, "web")).FullName;
        foreach (var file in Directory.GetFiles(Path.Combine(SourceFolder, "web")))
            File.Copy(file, Path.Combine(web, Path.GetFileName(file)));

        return folder;
    }

    /// <summary>Finds every plugin in <paramref name="pluginsDirectory"/> and loads the enabled ones into
    /// <paramref name="services"/>, as <c>AddPlugins</c> does, with the registry and the page service.</summary>
    public static List<DiscoveredPlugin> LoadInto(IServiceCollection services, string pluginsDirectory, params string[] enabledIds)
    {
        var state = new PluginsState { EnabledPluginIds = [.. enabledIds] };
        var plugins = PluginLoader.Discover(pluginsDirectory, state);

        PluginLoader.LoadAndRegister(services, plugins, new PluginSettingsConfiguration(state.Settings));
        services.AddSingleton<KHost.Abstractions.Services.IPluginRegistry>(new PluginRegistry(plugins));
        services.AddSingleton<IPluginPageService, PluginPageService>();

        return plugins;
    }
}
