using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using KHost.Abstractions.Models.Plugins;
using KHost.UnitTests.Domain.Services.Visualisations;

namespace KHost.UnitTests.Abstractions.Models;

/// <summary>The published manifest schema is what plugin authors' editors check against, so it must describe every
/// manifest the loader accepts: no field missing, nothing required that the loader lets go.</summary>
public class PluginManifestSchemaTests
{
    private static JsonObject Schema()
        => JsonNode.Parse(File.ReadAllText(Path.Combine(VisualiserPresetServiceTests.RepositoryRoot(),
            "src", "KHost.Abstractions", "Models", "Plugins", "manifest.schema.json")))!.AsObject();

    [Fact]
    public void Properties_NameEveryManifestField()
    {
        var declared = Schema()["properties"]!.AsObject().Select(p => p.Key).ToHashSet();
        var fields = typeof(PluginManifest).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToHashSet();

        Assert.Subset(declared, fields);
    }

    /// <summary>A theme-only plugin has no entry assembly; the loader takes it, so the schema must too.</summary>
    [Fact]
    public void Required_IsOnlyWhatEveryPluginHas()
    {
        var required = Schema()["required"]!.AsArray().Select(r => r!.GetValue<string>());

        Assert.Equal(["id", "name", "version"], required);
    }

    [Fact]
    public void Themes_DescribeANameAndAStylesheet()
    {
        var item = Schema()["properties"]!["themes"]!["items"]!;

        Assert.Equal(["file"], item["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal(["file", "name"], item["properties"]!.AsObject().Select(p => p.Key).Order());
    }

    [Fact]
    public void Sounds_DescribeANameAndAnAudioFile()
    {
        var item = Schema()["properties"]!["sounds"]!["items"]!;

        Assert.Equal(["file"], item["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal(["file", "name"], item["properties"]!.AsObject().Select(p => p.Key).Order());
    }

    /// <summary>The schema's file pattern lists the same audio types the loader keeps, so an editor neither
    /// passes a file the loader refuses nor flags one it would play.</summary>
    [Fact]
    public void Sounds_FilePattern_ListsTheTypesTheLoaderAccepts()
    {
        var pattern = Schema()["properties"]!["sounds"]!["items"]!["properties"]!["file"]!["pattern"]!.GetValue<string>();
        var alternation = System.Text.RegularExpressions.Regex.Match(pattern, @"\\\.\(([a-z0-9|]+)\)\$$").Groups[1].Value;

        Assert.Equal(
            PluginSoundFile.ContentTypes.Keys.Select(k => k.TrimStart('.')).Order(),
            alternation.Split('|').Order());
    }
}
