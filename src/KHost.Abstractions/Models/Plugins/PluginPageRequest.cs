namespace KHost.Abstractions.Models.Plugins;

/// <summary>A call a plugin's page made to its own API, <c>/plugins/{id}/pages/{key}/api/{path}</c>, as the
/// host hands it to <see cref="Services.IPluginPageHandler.HandleAsync"/>.</summary>
/// <remarks>Added in contracts 1.8.0. Plain data, so a plugin needs no web framework: read and answer it with
/// <c>KHost.Common.Plugins.PluginPageResults</c>. Only a call that passed the host's checks arrives: from
/// this machine, from the page itself (its per-open token, never another site), with a body under the host's
/// cap.</remarks>
public sealed record PluginPageRequest
{
    /// <summary>The key of the page that called, from the plugin's manifest.</summary>
    public required string PageKey { get; init; }

    /// <summary>The HTTP method, in upper case: <c>GET</c>, <c>POST</c>, <c>PUT</c>, <c>PATCH</c>,
    /// <c>DELETE</c>.</summary>
    public required string Method { get; init; }

    /// <summary>What followed <c>api/</c> in the address, decoded, with no leading slash: <c>songs/42</c>.
    /// Empty for the API's root.</summary>
    public required string Path { get; init; }

    /// <summary>The query string's values by name, ignoring case; a name given more than once keeps its last
    /// value.</summary>
    public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The body's media type as the page sent it (<c>application/json</c>), or null with no body.</summary>
    public string? ContentType { get; init; }

    /// <summary>The body's bytes; empty when the call carried none.</summary>
    public byte[] Body { get; init; } = [];
}
