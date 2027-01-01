using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Http;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Diagnostics;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves plugins' pages (manifest <c>pages</c>) and hands each page's API calls to its plugin's
/// <see cref="KHost.Abstractions.Services.IPluginPageHandler"/>.</summary>
/// <remarks>Both answer only for a page the plugin declared, that passed discovery's checks, while the plugin is
/// loaded (<see cref="IPluginPageService.Find"/>); anything else is a 404. A file is the one
/// <see cref="PluginPageFiles.Resolve"/> names, never a path the request builds. Off this machine both are refused
/// by <see cref="LanAccessPolicy"/> before they get here; the rules for this machine's browsers are
/// <see cref="PluginPageRequestRules"/>.</remarks>
public static class PluginPageEndpoints
{
    public const string FilesRoute = "/plugins/{pluginId}/pages/{key}/{**file}";
    public const string ApiRoute = "/plugins/{pluginId}/pages/{key}/api/{**path}";

    /// <summary>A page document may be framed only by the host's own pages: the dialog, never another site.</summary>
    internal const string ContentSecurityPolicy = "frame-ancestors 'self'";

    private const string LogCategory = "KHost.UserInterface.Endpoints.PluginPageEndpoints";

    /// <summary>The page's files: its <c>.html</c> documents with a fresh token written in, the rest as they are.</summary>
    public static IEndpointConventionBuilder MapPluginPageFiles(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(FilesRoute, ServeFileAsync);

    /// <summary>The page's API, any method the page may use: checked, then handed to the plugin.</summary>
    public static IEndpointConventionBuilder MapPluginPageApi(this IEndpointRouteBuilder endpoints)
        => endpoints.Map(ApiRoute, HandleApiAsync);

    internal static async Task ServeFileAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        KeepOwnStatus(context);
        response.Headers.XContentTypeOptions = "nosniff";

        if (!PluginPageRequestRules.MayLoadPageFile(request.Headers["Sec-Fetch-Site"]))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var pluginId = RouteValue(request, "pluginId");
        var page = context.RequestServices.GetRequiredService<IPluginPageService>().Find(pluginId, RouteValue(request, "key"));

        if (page is null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var file = RouteValue(request, "file");

        // The folder's own address opens the entry, whose relative links then resolve as the author wrote them.
        if (file.Length == 0)
        {
            response.Redirect(PluginPages.UrlFor(pluginId, page));
            return;
        }

        var path = PluginPageFiles.Resolve(page, file);

        if (path is null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var contentType = PluginPageFiles.ContentTypeFor(path)!;

        if (string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase))
        {
            var token = context.RequestServices.GetRequiredService<IPluginPageTokens>().Issue(pluginId, page.Key);
            var html = PluginPages.WithPageMeta(await File.ReadAllTextAsync(path, context.RequestAborted), token, PluginPages.ApiFor(pluginId, page.Key));

            // The token is in the body: never kept on disk, never framed by another site, never named to one.
            response.Headers.CacheControl = "no-store";
            response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
            response.Headers["Referrer-Policy"] = "same-origin";
            response.ContentType = contentType;
            await response.WriteAsync(html, context.RequestAborted);
            return;
        }

        response.Headers.CacheControl = "no-cache";
        response.ContentType = contentType;
        await response.SendFileAsync(path, context.RequestAborted);
    }

    internal static async Task HandleApiAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        KeepOwnStatus(context);
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.CacheControl = "no-store";

        // A preflight (OPTIONS) is refused like any other method, with no Access-Control-* header: a browser
        // then never sends the call another site's page asked for.
        if (!PluginPageRequestRules.ApiMethods.Contains(request.Method, StringComparer.OrdinalIgnoreCase))
        {
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        if (!PluginPageRequestRules.IsFromThePage(request.Headers["Sec-Fetch-Site"]))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var pluginId = RouteValue(request, "pluginId");
        var pages = context.RequestServices.GetRequiredService<IPluginPageService>();
        var page = pages.Find(pluginId, RouteValue(request, "key"));

        if (page is null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!context.RequestServices.GetRequiredService<IPluginPageTokens>().IsValid(pluginId, page.Key, request.Headers[PluginPageRequestRules.TokenHeader]))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var body = request.ContentLength > PluginPageRequestRules.MaxBodyBytes ? null : await ReadBodyAsync(request, context.RequestAborted);

        if (body is null)
        {
            response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var call = new PluginPageRequest
        {
            PageKey = page.Key,
            Method = request.Method.ToUpperInvariant(),
            Path = RouteValue(request, "path"),
            Query = request.Query.ToDictionary(q => q.Key, q => q.Value.LastOrDefault() ?? "", StringComparer.OrdinalIgnoreCase),
            ContentType = request.ContentType,
            Body = body,
        };

        PluginPageResponse? answer;
        var logger = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(LogCategory);

        try
        {
            answer = await pages.HandleAsync(pluginId, call, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The page gave up on the call; nobody is left to answer.
            return;
        }
        catch (Exception ex)
        {
            // The plugin's failure stays in the log: the page gets the status and nothing of the exception.
            logger?.LogError(ex, "Plugin {PluginId} page {PageKey} failed answering {Method} {Path}", pluginId, page.Key, call.Method, call.Path);
            response.StatusCode = StatusCodes.Status500InternalServerError;
            return;
        }

        if (answer is null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var status = answer.StatusCode is >= 200 and <= 599 ? answer.StatusCode : StatusCodes.Status500InternalServerError;
        if (status != answer.StatusCode)
            logger?.LogWarning("Plugin {PluginId} page {PageKey} answered {Method} {Path} with status {Status}; sent 500", pluginId, page.Key, call.Method, call.Path, answer.StatusCode);

        response.StatusCode = status;
        if (status is StatusCodes.Status204NoContent or StatusCodes.Status304NotModified || answer.Body is not { Length: > 0 } bytes) return;

        response.ContentType = IsHeaderSafe(answer.ContentType) ? answer.ContentType : "application/octet-stream";
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, context.RequestAborted);
    }

    /// <summary>The body, or null once it passes <see cref="PluginPageRequestRules.MaxBodyBytes"/> (a sender may
    /// say nothing of its length, or lie).</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;

        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > PluginPageRequestRules.MaxBodyBytes) return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>A refusal or a failure goes out as it is: a browser tab's host turns a bare error into the console's
    /// not-found page (status code pages), which a page's script can't read and which, before setup, redirects.</summary>
    private static void KeepOwnStatus(HttpContext context)
    {
        if (context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
            statusCodePages.Enabled = false;
    }

    private static bool IsHeaderSafe(string? value)
        => value is { Length: > 0 and <= 200 } && value.All(c => c >= ' ' && c < (char)127);

    private static string RouteValue(HttpRequest request, string name) => request.RouteValues[name] as string ?? "";
}
