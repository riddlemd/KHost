using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KHost.Abstractions.Models.Plugins;
using KHost.UnitTests.Domain.Services.Visualizations;

namespace KHost.UnitTests.Abstractions.Models;

/// <summary>The published manifest schema is what plugin authors' editors check against, so it must describe every
/// manifest the loader accepts: no field missing, nothing required that the loader lets go.</summary>
public class PluginManifestSchemaTests
{
    private static JsonObject Schema()
        => JsonNode.Parse(File.ReadAllText(Path.Combine(VisualizerPresetServiceTests.RepositoryRoot(),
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

    [Fact]
    public void Pages_DescribeAKeyTitleFolderEntryAndIcon()
    {
        var item = Schema()["properties"]!["pages"]!["items"]!;

        Assert.Equal(["folder", "key"], item["required"]!.AsArray().Select(r => r!.GetValue<string>()).Order());
        Assert.Equal(["entry", "folder", "icon", "key", "title"], item["properties"]!.AsObject().Select(p => p.Key).Order());
    }

    /// <summary>An author's editor flags the keys, folders and entries discovery refuses (PluginPageDiscoveryTests).</summary>
    [Theory]
    [InlineData("key", "offline-songs", true)]
    [InlineData("key", "Offline", false)]
    [InlineData("key", "off_line", false)]
    [InlineData("folder", "web", true)]
    [InlineData("folder", "assets/web", true)]
    [InlineData("folder", ".", false)]
    [InlineData("folder", "./", false)]
    [InlineData("folder", "", false)]
    [InlineData("folder", "..", false)]
    [InlineData("folder", "../other", false)]
    [InlineData("folder", "web/../..", false)]
    [InlineData("folder", "/etc", false)]
    [InlineData("folder", "C:/web", false)]
    [InlineData("folder", "web\\sub", false)]
    [InlineData("entry", "index.html", true)]
    [InlineData("entry", "app/start.html", true)]
    [InlineData("entry", "../index.html", false)]
    [InlineData("entry", ".index.html", false)]
    [InlineData("entry", "start.js", false)]
    public void Pages_Patterns_RefuseWhatDiscoveryRefuses(string field, string value, bool accepted)
    {
        var pattern = Schema()["properties"]!["pages"]!["items"]!["properties"]![field]!["pattern"]!.GetValue<string>();

        Assert.Equal(accepted, Regex.IsMatch(value, pattern));
    }

    [Fact]
    public void Pages_Description_NamesTheContractsThatBroughtThem()
        => Assert.Contains("1.8.0", Schema()["properties"]!["pages"]!["description"]!.GetValue<string>());

    /// <summary>The schema can't read the loader's list, so this keeps the two the same: an author's
    /// editor must accept exactly the clips the loader keeps.</summary>
    [Fact]
    public void Sounds_FileTypes_AreTheOnesTheLoaderKeeps()
    {
        var pattern = Schema()["properties"]!["sounds"]!["items"]!["properties"]!["file"]!["pattern"]!.GetValue<string>();
        var alternation = Regex.Match(pattern, @"\\\.\(([a-z0-9|]+)\)\$$");

        Assert.True(alternation.Success, $"No extension list at the end of the sounds file pattern: {pattern}");
        Assert.Equal(
            PluginSoundFile.ContentTypes.Keys.Select(k => k.TrimStart('.')).Order(),
            alternation.Groups[1].Value.Split('|').Order());
    }
}
