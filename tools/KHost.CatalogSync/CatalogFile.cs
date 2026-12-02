using System.Text.Json;
using System.Text.Json.Serialization;
using KHost.Abstractions.Models.Plugins;

namespace KHost.CatalogSync;

/// <summary>Reads and writes the catalog document, <c>plugins.json</c>.</summary>
public static class CatalogFile
{
    // Built once: JsonSerializer caches what it learns about a type per options instance.
    private static readonly JsonSerializerOptions _writeOptions = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The catalog at <paramref name="path"/>, or a fresh one when there is no file yet.</summary>
    /// <exception cref="InvalidOperationException">The file is of a schema this tool does not write.</exception>
    public static PluginCatalog Read(string path)
    {
        var fresh = new PluginCatalog { SchemaVersion = PluginCatalog.SupportedSchemaVersion };

        if (!File.Exists(path))
            return fresh;

        var catalog = JsonSerializer.Deserialize<PluginCatalog>(File.ReadAllText(path), JsonSerializerOptions.Web) ?? fresh;

        // Rewriting a document of another schema from this model would drop every field it does
        // not know and still claim that schema. Hosts reject such a catalog whole; so does the tool.
        if (catalog.SchemaVersion != PluginCatalog.SupportedSchemaVersion)
            throw new InvalidOperationException(
                $"{Path.GetFileName(path)} is schema {catalog.SchemaVersion}; this CatalogSync writes schema {PluginCatalog.SupportedSchemaVersion}. Update KHost before syncing.");

        return catalog;
    }

    /// <summary>The document as it is written to disk.</summary>
    /// <remarks>Nulls are omitted, not written: a neutral release carrying "rid": null is noise in a
    /// document people review, and syncing one plugin would rewrite every other entry to add it.</remarks>
    public static string Serialize(PluginCatalog catalog)
        => JsonSerializer.Serialize(catalog, _writeOptions) + Environment.NewLine;
}
