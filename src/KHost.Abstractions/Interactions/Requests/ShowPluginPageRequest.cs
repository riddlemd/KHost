namespace KHost.Abstractions.Interactions.Requests;

/// <summary>Asks the host to open one of a plugin's pages (manifest <c>pages</c>) in a dialog, as its
/// Plugins-page button does: from a search row, say, or a table action.</summary>
/// <remarks>Added in contracts 1.8.0. Completes when the host closes the dialog. A page that is not there
/// (a key the manifest does not declare, a plugin that is not loaded) is shown nowhere and completes at
/// once.</remarks>
public sealed record ShowPluginPageRequest : IInteractionRequest
{
    /// <summary>The plugin whose page to open: its manifest id, normally the sender's own.</summary>
    public required Guid PluginId { get; init; }

    /// <summary>The page's key in that plugin's manifest.</summary>
    public required string Key { get; init; }
}
