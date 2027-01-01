namespace KHost.Abstractions.Models.Plugins;

/// <summary>A plugin's answer to a call from its page, returned from
/// <see cref="Services.IPluginPageHandler.HandleAsync"/>.</summary>
/// <remarks>Added in contracts 1.8.0. Build one with <c>KHost.Common.Plugins.PluginPageResults</c>. The host
/// sends the status, the type and the body, and nothing else: no headers of the plugin's own, never cached.
/// A status outside 200 to 599 is sent as 500.</remarks>
public sealed record PluginPageResponse
{
    /// <summary>The HTTP status; 200 unless set.</summary>
    public int StatusCode { get; init; } = 200;

    /// <summary>The body's media type (<c>application/json; charset=utf-8</c>), or null with no body.</summary>
    public string? ContentType { get; init; }

    /// <summary>The body's bytes; empty for none.</summary>
    public byte[] Body { get; init; } = [];
}
