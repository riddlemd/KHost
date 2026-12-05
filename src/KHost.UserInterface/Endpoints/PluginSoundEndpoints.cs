using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves the Sound Board clips sound packs ship, to the console that plays them.</summary>
/// <remarks>The path is the loader's, from what the plugin declared and passed discovery's checks (an audio
/// file inside its folder, under the size cap), and only while the plugin is loaded; nothing in the
/// request names a file.</remarks>
public static class PluginSoundEndpoints
{
    public static IEndpointConventionBuilder MapPluginSounds(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/plugins/{pluginId}/sounds/{soundId}", (
            string pluginId,
            string soundId,
            IPluginsService plugins) =>
        {
            var path = PluginSounds.PathFor(plugins.Plugins, pluginId, soundId);

            if (path is null || !File.Exists(path))
                return Results.NotFound();

            var type = PluginSoundFile.ContentTypes.GetValueOrDefault(Path.GetExtension(path)) ?? "application/octet-stream";

            return Results.File(path, type, enableRangeProcessing: true);
        });
}
