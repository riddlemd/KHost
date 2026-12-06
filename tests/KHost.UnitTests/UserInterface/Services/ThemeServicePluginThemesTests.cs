using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services;

/// <summary>Themes a loaded plugin ships sit with the built-ins: read-only, served as the plugin wrote them,
/// labelled with the plugin, and gone with it.</summary>
public sealed class ThemeServicePluginThemesTests : IDisposable
{
    private const string PluginId = "7e000000-0000-4000-8000-0000000007e3";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "khost-plugin-themes-" + Guid.NewGuid().ToString("N"));
    private readonly ThemeServiceTests.FakeCache _cache = new();
    private readonly IMessageBroker _broker = new MessageBroker(NullLogger<MessageBroker>.Instance);
    private readonly IPluginsService _plugins = Substitute.For<IPluginsService>();
    private readonly List<DiscoveredPlugin> _discovered = [];

    public ThemeServicePluginThemesTests()
    {
        var themes = Path.Combine(_root, "web", "css", "themes");
        Directory.CreateDirectory(themes);
        File.WriteAllText(Path.Combine(themes, "grape.css"), ":root { --kh-primary: #5D2B90; }");
        _plugins.Plugins.Returns(_discovered);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private DiscoveredPlugin AddPlugin(PluginStatus status, params (string Id, string Name)[] themes)
    {
        var folder = Path.Combine(_root, "plugins", "pack");
        Directory.CreateDirectory(folder);
        var plugin = new DiscoveredPlugin
        {
            Directory = folder,
            Manifest = new PluginManifest { Id = Guid.Parse(PluginId), Name = "Neon Pack", Version = "1.0.0" },
            Status = status,
        };
        foreach (var (id, name) in themes)
        {
            var path = Path.Combine(folder, id + ".css");
            File.WriteAllText(path, ":root { --kh-primary: #ff00aa; --kh-text: #fafafa; }");
            plugin.Themes.Add(new PluginThemeFile(id, name, path));
        }
        _discovered.Add(plugin);
        return plugin;
    }

    private async Task<ThemeService> InitialisedAsync()
    {
        var env = Substitute.For<IWebHostEnvironment>();
        env.WebRootPath.Returns(Path.Combine(_root, "web"));
        var service = new ThemeService(_cache, env, NullLogger<ThemeService>.Instance, _broker, _plugins);
        await service.InitializeAsync();
        return service;
    }

    [Fact]
    public async Task ALoadedPluginsTheme_IsListedAfterTheBuiltIns_ReadOnly_AndLabelled()
    {
        AddPlugin(PluginStatus.Loaded, ("neon-night", "Neon Night"));

        var service = await InitialisedAsync();

        Assert.Equal(["grape", "neon-night"], service.AllThemes.Select(t => t.Id));
        var theme = service.Read("neon-night")!;
        Assert.True(theme.IsBuiltIn);
        Assert.Equal("Neon Night", theme.Name);
        Assert.Equal("Neon Pack", theme.PluginName);
        Assert.Contains("neon-night", service.AvailableThemes);
    }

    [Theory]
    [InlineData(PluginStatus.Disabled)]
    [InlineData(PluginStatus.Errored)]
    [InlineData(PluginStatus.Enabled)]
    public async Task APluginNotLoaded_OffersNoThemes(PluginStatus status)
    {
        AddPlugin(status, ("neon-night", "Neon Night"));

        var service = await InitialisedAsync();

        Assert.Null(service.Read("neon-night"));
    }

    /// <summary>Served from the plugin's own route, as the file it shipped.</summary>
    [Fact]
    public async Task APluginTheme_InUse_IsLinkedToThePluginsStylesheet()
    {
        AddPlugin(PluginStatus.Loaded, ("neon-night", "Neon Night"));
        var service = await InitialisedAsync();

        await service.SetThemeAsync("neon-night");

        Assert.Equal($"/plugins/{PluginId}/themes/neon-night.css", service.CurrentThemeHref);
        Assert.Equal(Path.Combine(_root, "plugins", "pack", "neon-night.css"), service.PluginStylesheetPath(PluginId, "neon-night"));
    }

    [Fact]
    public async Task PluginStylesheetPath_AnythingNotDeclared_IsNull()
    {
        AddPlugin(PluginStatus.Loaded, ("neon-night", "Neon Night"));
        var service = await InitialisedAsync();

        Assert.Null(service.PluginStylesheetPath(PluginId, "grape"));
        Assert.Null(service.PluginStylesheetPath(Guid.NewGuid().ToString(), "neon-night"));
        Assert.Null(service.PluginStylesheetPath(PluginId, "../neon-night"));
    }

    /// <summary>Duplicate reads the plugin's own values, as it does a built-in's.</summary>
    [Fact]
    public async Task APluginTheme_Duplicates_IntoAnEditableTheme()
    {
        AddPlugin(PluginStatus.Loaded, ("neon-night", "Neon Night"));
        var service = await InitialisedAsync();

        var values = await service.ReadVariablesAsync("neon-night");

        Assert.Equal("#ff00aa", values["--kh-primary"]);
        Assert.Equal("#fafafa", values["--kh-text"]);
    }

    /// <summary>A built-in keeps its name: a plugin cannot replace Grape by shipping grape.css.</summary>
    [Fact]
    public async Task APluginThemeNamedAsABuiltIn_IsLeftOut_WithAWarning()
    {
        var plugin = AddPlugin(PluginStatus.Loaded, ("grape", "Grape?"));

        var service = await InitialisedAsync();

        Assert.Equal(["grape"], service.AllThemes.Select(t => t.Id));
        Assert.Null(service.Read("grape")!.PluginName);
        Assert.Contains(plugin.Warnings, w => w.Contains("grape", StringComparison.Ordinal));
    }

    /// <summary>The host made "Neon" and kept it on; a pack shipping neon.css was installed later. The host's
    /// own theme keeps the id, and the plugin's row says why its theme is missing.</summary>
    [Fact]
    public async Task AHostsOwnThemeNamedAsAPluginTheme_KeepsWorking_AndThePluginsIsLeftOutWithAWarning()
    {
        var first = await InitialisedAsync();
        await first.SaveAsync(new ThemeDefinition { Id = first.BuildId("Neon"), Name = "Neon", IsEnabled = true,
            Variables = new() { ["--kh-primary"] = "#00ffcc" } });
        await first.SetThemeAsync("neon");

        var plugin = AddPlugin(PluginStatus.Loaded, ("neon", "Neon (pack)"));
        var service = await InitialisedAsync();

        Assert.Equal("neon", service.CurrentTheme);
        var neon = Assert.Single(service.AllThemes, t => t.Id == "neon");
        Assert.False(neon.IsBuiltIn);
        Assert.Null(neon.PluginName);
        Assert.Equal(200, await CustomStylesheetStatusAsync(service, "neon"));
        Assert.Null(service.PluginStylesheetPath(PluginId, "neon"));
        Assert.Contains(plugin.Warnings, w => w.Contains("'neon'", StringComparison.Ordinal)
                                              && w.Contains("your own", StringComparison.Ordinal));
    }

    private static async Task<int> CustomStylesheetStatusAsync(IThemeService themes, string themeId)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(themes);
        await using var app = builder.Build();
        app.MapThemeStylesheets();
        var endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/css/themes/custom/{themeId}.css");
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.RouteValues["themeId"] = themeId;
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);

        return context.Response.StatusCode;
    }

    /// <summary>The plugin removed or switched off: the theme in use falls back rather than vanishing.</summary>
    [Fact]
    public async Task APluginThemeSaved_WithThePluginGone_FallsBackToTheDefault()
    {
        await _cache.SaveAsync("theme", "neon-night");

        var service = await InitialisedAsync();

        Assert.Equal("grape", service.CurrentTheme);
    }
}
