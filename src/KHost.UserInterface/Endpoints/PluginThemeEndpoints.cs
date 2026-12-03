using KHost.UserInterface.Services;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves the theme stylesheets plugins ship, as written, like a built-in's static file.</summary>
/// <remarks>The path is the theme service's, from what the plugin declared and passed discovery's checks
/// (a .css file inside its folder, under the size cap); nothing in the request names a file.</remarks>
public static class PluginThemeEndpoints
{
    public static IEndpointConventionBuilder MapPluginThemes(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/plugins/{pluginId}/themes/{themeId}.css", (
            string pluginId,
            string themeId,
            IThemeService themes) =>
        {
            var path = themes.PluginStylesheetPath(pluginId, themeId);

            return path is not null && File.Exists(path) ? Results.File(path, "text/css") : Results.NotFound();
        });
}
