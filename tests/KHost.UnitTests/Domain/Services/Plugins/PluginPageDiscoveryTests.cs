using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.Common.Plugins;
using KHost.Domain.Services.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.Domain.Services.Plugins;

/// <summary>A plugin can ship pages (contracts 1.8.0): folders of HTML the host serves and opens in a dialog. What
/// discovery keeps, and what it refuses with a warning to the author.</summary>
public sealed class PluginPageDiscoveryTests : IDisposable
{
    private const string Id = "60000000-0000-4000-8000-0000000006a1";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-plugin-pages-");

    private string PluginsDir => Path.Combine(_root.FullName, "plugins");
    private string Folder => Path.Combine(PluginsDir, "pages-plugin");

    public void Dispose()
    {
        // A loaded plugin's assembly stays locked until the process ends.
        try { _root.Delete(recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    /// <summary>A content-only plugin (no code) with pages, so discovery is all that runs.</summary>
    private void WritePlugin(string pagesJson, params (string File, int Bytes)[] files)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, PluginLoader.ManifestFileName), $$"""
            { "id": "{{Id}}", "name": "Pages Plugin", "version": "1.0.0", "pages": {{pagesJson}} }
            """);
        foreach (var (file, bytes) in files)
        {
            var path = Path.Combine(Folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[bytes]);
        }
    }

    private DiscoveredPlugin Discover()
        => Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState { EnabledPluginIds = [Id] }));

    [Fact]
    public void APage_IsKept_WithItsFolderEntryTitleAndIcon()
    {
        WritePlugin("""[{ "key": "offline", "title": "Offline songs", "folder": "web", "entry": "app/start.html", "icon": "cloud" }]""",
            ("web/app/start.html", 10), ("web/app.css", 10));

        var plugin = Discover();

        Assert.Equal(PluginStatus.Enabled, plugin.Status);
        var page = Assert.Single(plugin.Pages);
        Assert.Equal("offline", page.Key);
        Assert.Equal("Offline songs", page.Title);
        Assert.Equal(Path.Combine(plugin.Directory, "web"), page.Folder);
        Assert.Equal("app/start.html", page.Entry);
        Assert.Equal("cloud", page.Icon);
        Assert.Empty(plugin.Warnings);
    }

    [Fact]
    public void APageWithNoTitleOrEntry_IsNamedAfterItsKeyAndOpensOnIndex()
    {
        WritePlugin("""[{ "key": "offline-songs", "folder": "web" }]""", ("web/index.html", 10));

        var page = Assert.Single(Discover().Pages);

        Assert.Equal("Offline Songs", page.Title);
        Assert.Equal(PluginPage.DefaultEntry, page.Entry);
        Assert.Null(page.Icon);
    }

    /// <summary>No code: a plugin of pages alone is content, not broken, and needs the contracts that brought pages.</summary>
    [Fact]
    public void APagesOnlyPlugin_IsFoundAndNeedsContracts180()
    {
        WritePlugin("""[{ "key": "main", "folder": "web" }]""", ("web/index.html", 10));

        Assert.Equal(PluginStatus.Enabled, Discover().Status);
        Assert.Equal(ContractsVersion.Parse("1.8.0"), PluginRequirements.PluginPages);
        Assert.Equal(PluginRequirements.PluginPages, PluginRequirements.ReadFromFolder(Folder, PluginLoader.ReadManifest(Folder)!));
    }

    [Theory]
    [InlineData("Offline")]
    [InlineData("off line")]
    [InlineData("off_line")]
    [InlineData("-offline")]
    [InlineData("")]
    [InlineData("../x")]
    public void AKeyThatIsNotLowercaseLettersDigitsAndDashes_IsRefused(string key)
    {
        WritePlugin($$"""[{ "key": "{{key}}", "folder": "web" }]""", ("web/index.html", 10));

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("lowercase letters, digits and dashes"));
    }

    [Fact]
    public void AKeyDeclaredTwice_KeepsTheFirst()
    {
        WritePlugin("""[{ "key": "main", "title": "First", "folder": "web" }, { "key": "main", "title": "Second", "folder": "web" }]""",
            ("web/index.html", 10));

        var plugin = Discover();

        Assert.Equal("First", Assert.Single(plugin.Pages).Title);
        Assert.Contains(plugin.Warnings, w => w.Contains("declared twice"));
    }

    /// <summary>The host serves the folder: one outside the plugin, or the plugin's own root (its assemblies,
    /// its manifest), would serve files no page should.</summary>
    [Theory]
    [InlineData("..")]
    [InlineData("../other")]
    [InlineData("web/../..")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("")]
    public void AFolderOutsideThePluginOrItsRoot_IsRefused(string folder)
    {
        WritePlugin($$"""[{ "key": "main", "folder": {{System.Text.Json.JsonSerializer.Serialize(folder)}} }]""", ("index.html", 10), ("web/index.html", 10));

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("must be a folder inside the plugin's own"));
    }

    [Fact]
    public void ARootedFolder_IsRefused()
    {
        var rooted = Directory.CreateDirectory(Path.Combine(_root.FullName, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(rooted, "index.html"), "x");
        WritePlugin($$"""[{ "key": "main", "folder": {{System.Text.Json.JsonSerializer.Serialize(rooted)}} }]""");

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("must be a folder inside the plugin's own"));
    }

    [Fact]
    public void AMissingFolder_IsRefused()
    {
        WritePlugin("""[{ "key": "main", "folder": "web" }]""");

        Assert.Contains(Discover().Warnings, w => w.Contains("is missing"));
    }

    [Theory]
    [InlineData("start.htm")]
    [InlineData("start.js")]
    [InlineData("../index.html")]
    [InlineData("/index.html")]
    [InlineData("C:/index.html")]
    [InlineData("sub/../index.html")]
    public void AnEntryThatIsNotAnHtmlFileInsideTheFolder_IsRefused(string entry)
    {
        WritePlugin($$"""[{ "key": "main", "folder": "web", "entry": "{{entry}}" }]""", ("web/index.html", 10), ("index.html", 10));

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("must be an .html file inside its folder"));
    }

    [Fact]
    public void AMissingEntry_IsRefused()
    {
        WritePlugin("""[{ "key": "main", "folder": "web", "entry": "start.html" }]""", ("web/index.html", 10));

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("'start.html' is missing"));
    }

    [Fact]
    public void AFolderOverTheCap_IsRefused()
    {
        WritePlugin("""[{ "key": "main", "folder": "web" }]""",
            ("web/index.html", 10), ("web/a.png", (int)(PluginPage.MaxTotalBytes / 2)), ("web/b.png", (int)(PluginPage.MaxTotalBytes / 2)));

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("more than 5 MB"));
    }

    /// <summary>Only served files count: a big file the host would never serve costs the page nothing.</summary>
    [Fact]
    public void AFolderAtTheCap_IsKept_AndFilesNeverServedAreNamed()
    {
        WritePlugin("""[{ "key": "main", "folder": "web" }]""",
            ("web/index.html", 10), ("web/a.png", (int)PluginPage.MaxTotalBytes - 10), ("web/video.mp4", 1024), ("web/README.md", 10));

        var plugin = Discover();

        Assert.Single(plugin.Pages);
        var warning = Assert.Single(plugin.Warnings);
        Assert.Contains("never serves", warning);
        Assert.Contains("video.mp4", warning);
        Assert.Contains("README.md", warning);
    }

    [Fact]
    public void AFolderHoldingALink_IsRefused()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "secret.js"), "x");
        WritePlugin("""[{ "key": "main", "folder": "web" }]""", ("web/index.html", 10));
        Directory.CreateSymbolicLink(Path.Combine(Folder, "web", "elsewhere"), outside);

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("'elsewhere' is a symbolic link"));
    }

    [Fact]
    public void AFolderThatIsALink_IsRefused()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "index.html"), "x");
        WritePlugin("""[{ "key": "main", "folder": "web" }]""");
        Directory.CreateSymbolicLink(Path.Combine(Folder, "web"), outside);

        var plugin = Discover();

        Assert.Empty(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("symbolic link"));
    }

    [Fact]
    public void ANullPagesEntry_IsSkippedWithAWarning()
    {
        WritePlugin("""[null, { "key": "main", "folder": "web" }]""", ("web/index.html", 10));

        var plugin = Discover();

        Assert.Single(plugin.Pages);
        Assert.Contains(plugin.Warnings, w => w.Contains("\"pages\" list"));
    }

    // ---- Loading ----

    /// <summary>The sample plugin, loaded as the host loads it: its page kept, its handler bound to its id, the
    /// row showing it has pages.</summary>
    [Fact]
    public void LoadAndRegister_ThePagePluginsHandler_IsBoundToItsId()
    {
        SamplePagePlugin.InstallInto(PluginsDir);
        var services = new ServiceCollection();

        var plugin = Assert.Single(SamplePagePlugin.LoadInto(services, PluginsDir, SamplePagePlugin.Id));
        using var provider = services.BuildServiceProvider();

        Assert.Equal(PluginStatus.Loaded, plugin.Status);
        Assert.Equal(SamplePagePlugin.PageKey, Assert.Single(plugin.Pages).Key);
        Assert.Contains("Pages", plugin.Capabilities);
        var binding = Assert.Single(provider.GetServices<PluginPageBinding>());
        Assert.Equal(SamplePagePlugin.Id, binding.PluginId);
        Assert.Same(provider.GetRequiredService<IPluginPageHandler>(), binding.Handler);
    }

    [Fact]
    public void LoadAndRegister_APluginWithoutAPageHandler_RegistersNoBinding()
    {
        WritePlugin("""[{ "key": "main", "folder": "web" }]""", ("web/index.html", 10));
        var services = new ServiceCollection();

        var plugin = Assert.Single(SamplePagePlugin.LoadInto(services, PluginsDir, Id));

        Assert.Equal(PluginStatus.Loaded, plugin.Status);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(PluginPageBinding));
    }
}
