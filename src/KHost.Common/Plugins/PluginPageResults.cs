using System.Text;
using System.Text.Json;
using KHost.Abstractions.Models.Plugins;

namespace KHost.Common.Plugins;

/// <summary>Reading a call from a plugin's page and building the answer, for an
/// <see cref="KHost.Abstractions.Services.IPluginPageHandler"/>: JSON in and out with the web defaults
/// (camelCase names, case-insensitive reads), plain text, and the bare statuses.</summary>
/// <remarks>Added in contracts 1.8.0.</remarks>
public static class PluginPageResults
{
    /// <summary>The JSON type every helper here answers with.</summary>
    public const string JsonContentType = "application/json; charset=utf-8";

    /// <summary>The plain-text type <see cref="Text"/> answers with.</summary>
    public const string TextContentType = "text/plain; charset=utf-8";

    /// <summary><paramref name="value"/> as JSON (camelCase names), with <paramref name="statusCode"/>.</summary>
    public static PluginPageResponse Json<T>(T value, int statusCode = 200) => new()
    {
        StatusCode = statusCode,
        ContentType = JsonContentType,
        Body = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web),
    };

    /// <summary><paramref name="text"/> as UTF-8 plain text, with <paramref name="statusCode"/>.</summary>
    public static PluginPageResponse Text(string text, int statusCode = 200) => new()
    {
        StatusCode = statusCode,
        ContentType = TextContentType,
        Body = Encoding.UTF8.GetBytes(text),
    };

    /// <summary>204: done, nothing to say.</summary>
    public static PluginPageResponse NoContent() => new() { StatusCode = 204 };

    /// <summary>404: the page asked for something the plugin has no answer for.</summary>
    public static PluginPageResponse NotFound() => new() { StatusCode = 404 };

    /// <summary>405: the path is known, the method is not.</summary>
    public static PluginPageResponse MethodNotAllowed() => new() { StatusCode = 405 };

    /// <summary>400 with <c>{ "error": message }</c>, for the page to show: a line a host can act on, never a
    /// stack trace.</summary>
    public static PluginPageResponse BadRequest(string message) => Json(new { error = message }, 400);

    /// <summary>The request's body read as JSON into <typeparamref name="T"/> (names matched ignoring case), or
    /// the default when there is no body or it is not JSON of that shape.</summary>
    public static T? ReadJson<T>(this PluginPageRequest request)
    {
        if (request.Body.Length == 0) return default;

        try
        {
            return JsonSerializer.Deserialize<T>(request.Body, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>Whether the request used <paramref name="method"/> (<c>GET</c>, <c>POST</c>…), ignoring case.</summary>
    public static bool IsMethod(this PluginPageRequest request, string method)
        => string.Equals(request.Method, method, StringComparison.OrdinalIgnoreCase);
}
