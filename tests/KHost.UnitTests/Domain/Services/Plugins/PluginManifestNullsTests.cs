using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Plugins;

namespace KHost.UnitTests.Domain.Services.Plugins;

/// <summary>A manifest that writes a list out as <c>null</c>, or puts a <c>null</c> in one, is a
/// plugin author's slip, not a reason to stop KHost starting. Before this, any of these threw out
/// of <see cref="PluginLoader.Discover"/> and the app died before its window opened, taking every
/// other plugin with it.</summary>
public sealed class PluginManifestNullsTests : IDisposable
{
    private const string BadId = "6c000000-0000-4000-8000-0000000006c1";
    private const string GoodId = "6c000000-0000-4000-8000-0000000006c2";
    private const string GoodSounds = """[{ "name": "Bell", "file": "bell.mp3" }]""";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-plugin-nulls-");

    private string PluginsDir => Path.Combine(_root.FullName, "plugins");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); }
        catch (IOException) { }
    }

    private void WritePlugin(string folder, string id, string extraJson, bool withBell = true)
    {
        var dir = Path.Combine(PluginsDir, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginLoader.ManifestFileName),
            $$"""{ "id": "{{id}}", "name": "{{folder}}", "version": "1.0.0", {{extraJson}} }""");
        if (withBell) File.WriteAllBytes(Path.Combine(dir, "bell.mp3"), new byte[10]);
    }

    private List<DiscoveredPlugin> Discover()
        => PluginLoader.Discover(PluginsDir, new PluginsState { EnabledPluginIds = [BadId, GoodId] });

    private DiscoveredPlugin DiscoverOnly() => Assert.Single(Discover());

    [Theory]
    [InlineData("themes")]
    [InlineData("settings")]
    [InlineData("buttons")]
    [InlineData("importFormats")]
    [InlineData("pages")]
    public void ANullListBesideGoodSounds_ReadsAsEmpty(string list)
    {
        WritePlugin("pack", BadId, $"\"sounds\": {GoodSounds}, \"{list}\": null");

        var plugin = DiscoverOnly();

        Assert.Equal(PluginStatus.Enabled, plugin.Status);
        Assert.Equal("bell", Assert.Single(plugin.Sounds).Id);
        Assert.Empty(plugin.Manifest!.Themes);
        Assert.Empty(plugin.Manifest.Settings);
        Assert.Empty(plugin.Manifest.Buttons);
        Assert.Empty(plugin.Manifest.ImportFormats);
        Assert.Empty(plugin.Manifest.Pages);
        Assert.Empty(plugin.Warnings);
    }

    /// <summary>With no code and every content list null there is nothing to offer: the ordinary
    /// "nothing to load" refusal, on that plugin's row.</summary>
    [Theory]
    [InlineData("\"sounds\": null")]
    [InlineData("\"themes\": null")]
    [InlineData("\"sounds\": null, \"themes\": null")]
    [InlineData("\"pages\": null")]
    [InlineData("\"sounds\": null, \"themes\": null, \"pages\": null")]
    public void NullContentAndNoCode_IsThatPluginsError(string lists)
    {
        WritePlugin("pack", BadId, lists, withBell: false);

        var plugin = DiscoverOnly();

        Assert.Equal(PluginStatus.Errored, plugin.Status);
        Assert.Contains("no themes, sounds, pages or other content", plugin.Error);
    }

    [Theory]
    [InlineData("sounds", """[null, { "name": "Bell", "file": "bell.mp3" }]""")]
    [InlineData("themes", """[null]""")]
    [InlineData("settings", """[null]""")]
    [InlineData("buttons", """[null]""")]
    [InlineData("importFormats", """[null]""")]
    [InlineData("pages", """[null]""")]
    public void ANullEntry_IsSkippedWithAWarning(string list, string value)
    {
        var lists = list == "sounds" ? $"\"sounds\": {value}" : $"\"sounds\": {GoodSounds}, \"{list}\": {value}";
        WritePlugin("pack", BadId, lists);

        var plugin = DiscoverOnly();

        Assert.Equal(PluginStatus.Enabled, plugin.Status);
        Assert.Equal("bell", Assert.Single(plugin.Sounds).Id);
        var warning = Assert.Single(plugin.Warnings);
        Assert.Contains($"\"{list}\"", warning);
    }

    [Fact]
    public void ABrokenPlugin_LeavesTheOthersLoading()
    {
        WritePlugin("a-bad", BadId, "\"sounds\": null", withBell: false);
        WritePlugin("b-good", GoodId, $"\"sounds\": {GoodSounds}");

        var plugins = Discover();

        Assert.Equal(PluginStatus.Errored, plugins.Single(p => p.Manifest?.Id == Guid.Parse(BadId)).Status);
        var good = plugins.Single(p => p.Manifest?.Id == Guid.Parse(GoodId));
        Assert.Equal(PluginStatus.Enabled, good.Status);
        Assert.Single(good.Sounds);
    }

    /// <summary>The last guard: whatever else a plugin folder holds that the loader did not foresee
    /// (here a file name with a NUL in it, which the path API refuses), that plugin errors and the rest load.</summary>
    [Fact]
    public void AnythingUnforeseenInOnePlugin_ErrorsThatPluginAlone()
    {
        WritePlugin("a-bad", BadId, $"\"sounds\": {GoodSounds}, \"themes\": [{{ \"file\": \"bad\\u0000name.css\" }}]");
        WritePlugin("b-good", GoodId, $"\"sounds\": {GoodSounds}");

        var plugins = Discover();

        var bad = plugins.Single(p => p.Directory.EndsWith("a-bad", StringComparison.Ordinal));
        Assert.Equal(PluginStatus.Errored, bad.Status);
        Assert.False(string.IsNullOrWhiteSpace(bad.Error));
        Assert.DoesNotContain("Invalid manifest", bad.Error);
        Assert.Equal(PluginStatus.Enabled, plugins.Single(p => p.Manifest?.Id == Guid.Parse(GoodId)).Status);
    }
}
