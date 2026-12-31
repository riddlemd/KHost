using KHost.UserInterface.Services;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves the page kit plugins' pages load: the theme in use with the console's base classes, and the
/// script that talks to the host.</summary>
/// <remarks>Neither holds anything private (a theme, a script), so neither asks for a token; both are refused
/// off this machine like every other <c>/plugins/</c> route (<see cref="Http.LanAccessPolicy"/>).</remarks>
public static class PluginPageKitEndpoints
{
    public const string StylesheetRoute = "/plugins/_kit/page-kit.css";
    public const string ScriptRoute = "/plugins/_kit/page-kit.js";

    public static IEndpointConventionBuilder MapPluginPageKitStylesheet(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(StylesheetRoute, async (HttpContext context) =>
        {
            var themes = context.RequestServices.GetRequiredService<IThemeService>();
            var css = PluginPageKit.BuildStylesheet(await themes.ReadVariablesAsync(themes.CurrentTheme));

            await WriteAsync(context, css, "text/css; charset=utf-8");
        });

    public static IEndpointConventionBuilder MapPluginPageKitScript(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(ScriptRoute, (HttpContext context) => WriteAsync(context, PluginPageKit.Script, "text/javascript; charset=utf-8"));

    // Revalidated on every load (no-cache, by ETag): a theme switch must reach the next page opened.
    private static async Task WriteAsync(HttpContext context, string text, string contentType)
    {
        var etag = PluginPageKit.ETagFor(text);
        var response = context.Response;
        response.Headers.CacheControl = "no-cache";
        response.Headers.ETag = etag;
        response.Headers.XContentTypeOptions = "nosniff";

        if (context.Request.Headers.IfNoneMatch.Contains(etag))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        response.ContentType = contentType;
        await response.WriteAsync(text, context.RequestAborted);
    }
}
