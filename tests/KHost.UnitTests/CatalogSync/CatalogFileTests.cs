using KHost.Abstractions.Models.Plugins;
using KHost.CatalogSync;

namespace KHost.UnitTests.CatalogSync;

public class CatalogFileTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-catalog-file-");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void Read_NoFileYet_StartsACatalogAtTheSupportedSchema()
    {
        var catalog = CatalogFile.Read(Path.Combine(_root.FullName, "plugins.json"));

        Assert.Equal(PluginCatalog.SupportedSchemaVersion, catalog.SchemaVersion);
        Assert.Empty(catalog.Plugins);
    }

    [Fact]
    public void Read_TheSupportedSchema_ReadsItsPlugins()
    {
        var path = Write($$"""{ "schemaVersion": {{PluginCatalog.SupportedSchemaVersion}}, "plugins": [ { "id": "0a000000-0000-4000-8000-0000000000d1", "name": "Example" } ] }""");

        Assert.Equal("Example", Assert.Single(CatalogFile.Read(path).Plugins).Name);
    }

    /// <summary>Rewriting a newer document from this model would drop every field it does not know
    /// and still claim the newer schema; hosts reject such a catalog whole, and so must the tool.</summary>
    [Theory]
    [InlineData(PluginCatalog.SupportedSchemaVersion + 1)]
    [InlineData(0)]
    public void Read_ASchemaThisToolDoesNotWrite_IsRefused(int schemaVersion)
    {
        var path = Write($$"""{ "schemaVersion": {{schemaVersion}}, "plugins": [] }""");

        var refusal = Assert.Throws<InvalidOperationException>(() => CatalogFile.Read(path));

        Assert.Contains(schemaVersion.ToString(), refusal.Message);
    }

    private string Write(string json)
    {
        var path = Path.Combine(_root.FullName, "plugins.json");
        File.WriteAllText(path, json);

        return path;
    }
}
