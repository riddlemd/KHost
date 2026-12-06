using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.Domain.Services.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.Domain.Services.Plugins;

/// <summary>A plugin can ship themes: stylesheets the host serves like its built-ins, from a plugin that
/// may carry nothing else.</summary>
public sealed class PluginThemeDiscoveryTests : IDisposable
{
    private const string Id = "7e000000-0000-4000-8000-0000000007e1";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-plugin-themes-");

    private string PluginsDir => Path.Combine(_root.FullName, "plugins");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); }
        catch (IOException) { }
    }

    private string WriteThemePlugin(string themesJson, params (string File, string Content)[] files)
    {
        var folder = Path.Combine(PluginsDir, "neon-pack");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, PluginLoader.ManifestFileName), $$"""
            { "id": "{{Id}}", "name": "Neon Pack", "version": "1.0.0", "themes": {{themesJson}} }
            """);
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return folder;
    }

    private DiscoveredPlugin DiscoverEnabled()
        => Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState { EnabledPluginIds = [Id] }));

    /// <summary>No .dll: a plugin that only carries themes is not broken for lacking code.</summary>
    [Fact]
    public void AThemeOnlyPlugin_IsFound_WithItsTheme()
    {
        WriteThemePlugin("""[{ "name": "Neon Night", "file": "themes/neon-night.css" }]""",
            ("themes/neon-night.css", ":root { --kh-primary: #ff00aa; }"));

        var plugin = DiscoverEnabled();

        Assert.Equal(PluginStatus.Enabled, plugin.Status);
        var theme = Assert.Single(plugin.Themes);
        Assert.Equal("neon-night", theme.Id);
        Assert.Equal("Neon Night", theme.Name);
        Assert.Equal(Path.Combine(plugin.Directory, "themes", "neon-night.css"), theme.Path);
        Assert.Empty(plugin.Warnings);
    }

    [Fact]
    public void AThemeWithNoName_IsNamedAfterItsFile()
    {
        WriteThemePlugin("""[{ "file": "deep-sea.css" }]""", ("deep-sea.css", ":root {}"));

        Assert.Equal("Deep Sea", Assert.Single(DiscoverEnabled().Themes).Name);
    }

    /// <summary>Each refused theme is told to the author on the Plugins page; the rest still load.</summary>
    [Theory]
    [InlineData("../outside.css", "outside the plugin folder")]
    [InlineData("/etc/hosts.css", "outside the plugin folder")]
    [InlineData("notes.txt", "not a .css file")]
    [InlineData("missing.css", "is missing")]
    [InlineData("Bad Name!.css", "letters, digits and dashes")]
    public void ABadThemeFile_IsAWarning_AndLeftOut(string file, string expected)
    {
        WriteThemePlugin($$"""[{ "file": "{{file}}" }, { "file": "good.css" }]""",
            ("good.css", ":root {}"), ("notes.txt", "x"), ("Bad Name!.css", ":root {}"));
        File.WriteAllText(Path.Combine(_root.FullName, "plugins", "outside.css"), ":root {}");

        var plugin = DiscoverEnabled();

        Assert.Equal("good", Assert.Single(plugin.Themes).Id);
        Assert.Contains(plugin.Warnings, w => w.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void AnOversizedThemeFile_IsAWarning_AndLeftOut()
    {
        WriteThemePlugin("""[{ "file": "huge.css" }]""", ("huge.css", new string('a', PluginThemeFile.MaxBytes + 1)));

        var plugin = DiscoverEnabled();

        Assert.Empty(plugin.Themes);
        Assert.Contains(plugin.Warnings, w => w.Contains("larger than", StringComparison.Ordinal));
    }

    [Fact]
    public void TwoThemesOfOneId_KeepTheFirst()
    {
        WriteThemePlugin("""[{ "file": "a/neon.css" }, { "file": "b/neon.css" }]""", ("a/neon.css", ":root {}"), ("b/neon.css", ":root {}"));

        var plugin = DiscoverEnabled();

        Assert.Equal(Path.Combine(plugin.Directory, "a", "neon.css"), Assert.Single(plugin.Themes).Path);
        Assert.Contains(plugin.Warnings, w => w.Contains("twice", StringComparison.Ordinal));
    }

    /// <summary>No code and nothing else to offer is still a broken plugin.</summary>
    [Fact]
    public void APluginWithNoCode_AndNoThemes_IsErrored()
    {
        WriteThemePlugin("[]");

        var plugin = DiscoverEnabled();

        Assert.Equal(PluginStatus.Errored, plugin.Status);
        Assert.Contains("no entry assembly", plugin.Error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Loading has nothing to scan; the row still says what it brought.</summary>
    [Fact]
    public void AThemeOnlyPlugin_Loads_AndListsThemesAsWhatItOffers()
    {
        WriteThemePlugin("""[{ "file": "neon.css" }]""", ("neon.css", ":root {}"));
        var plugins = PluginLoader.Discover(PluginsDir, new PluginsState { EnabledPluginIds = [Id] });

        PluginLoader.LoadAndRegister(new ServiceCollection(), plugins, new PluginSettingsConfiguration());

        var plugin = Assert.Single(plugins);
        Assert.Equal(PluginStatus.Loaded, plugin.Status);
        Assert.Contains("Themes", plugin.Capabilities);
    }

    /// <summary>The first contracts that know a plugin may carry no code: older hosts refuse it cleanly.</summary>
    [Fact]
    public void AThemeOnlyPlugin_NeedsTheContractsThatIntroducedThemes()
    {
        var folder = WriteThemePlugin("""[{ "file": "neon.css" }]""", ("neon.css", ":root {}"));

        Assert.Equal(PluginRequirements.ContentOnly, PluginRequirements.ReadFromFolder(folder, PluginLoader.ReadManifest(folder)!));
        Assert.Equal(ContractsVersion.Parse("1.2.0"), PluginRequirements.ContentOnly);
    }
}
