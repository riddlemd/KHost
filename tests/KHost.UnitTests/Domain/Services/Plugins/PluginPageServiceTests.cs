using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Plugins;

namespace KHost.UnitTests.Domain.Services.Plugins;

/// <summary>Finding a plugin's page by id and key, and handing its calls to the plugin's own handler.</summary>
public sealed class PluginPageServiceTests
{
    private const string Id = "70000000-0000-4000-8000-0000000007a1";
    private readonly IPluginRegistry _registry = Substitute.For<IPluginRegistry>();
    private readonly IPluginPageHandler _handler = Substitute.For<IPluginPageHandler>();
    private static readonly PluginPage Main = new("main", "Main", "/plugins/p/web", "index.html", null);

    private PluginPageService Service(PluginStatus status = PluginStatus.Loaded, bool withHandler = true)
    {
        var plugin = new DiscoveredPlugin
        {
            Directory = "/plugins/p",
            Status = status,
            Manifest = new PluginManifest { Id = Guid.Parse(Id), Name = "P", Version = "1.0.0" },
        };
        plugin.Pages.Add(Main);
        _registry.Plugins.Returns([plugin]);

        return new PluginPageService(withHandler ? [new PluginPageBinding(Id, _handler)] : [], _registry);
    }

    [Fact]
    public void Find_ALoadedPluginsPage_IsThatPage()
        => Assert.Same(Main, Service().Find(Id, "main"));

    [Fact]
    public void Find_MatchesThePluginIdIgnoringCase()
        => Assert.Same(Main, Service().Find(Id.ToUpperInvariant(), "main"));

    [Fact]
    public void Find_TheKeyIsExact()
        => Assert.Null(Service().Find(Id, "Main"));

    [Theory]
    [InlineData(PluginStatus.Disabled)]
    [InlineData(PluginStatus.Enabled)]
    [InlineData(PluginStatus.Errored)]
    [InlineData(PluginStatus.Incompatible)]
    public void Find_APluginThatIsNotLoaded_HasNoPage(PluginStatus status)
    {
        var service = Service(status);

        Assert.Null(service.Find(Id, "main"));
        Assert.Empty(service.PagesFor(Id));
    }

    [Fact]
    public void Find_AnUnknownPlugin_HasNoPage()
        => Assert.Null(Service().Find("80000000-0000-4000-8000-0000000008a1", "main"));

    [Fact]
    public async Task HandleAsync_HandsTheCallToThePluginsHandler()
    {
        var request = new PluginPageRequest { PageKey = "main", Method = "GET", Path = "count" };
        var answer = new PluginPageResponse { StatusCode = 201 };
        _handler.HandleAsync(request, Arg.Any<CancellationToken>()).Returns(answer);

        Assert.Same(answer, await Service().HandleAsync(Id, request));
    }

    [Fact]
    public async Task HandleAsync_APluginWithNoHandler_AnswersNull()
        => Assert.Null(await Service(withHandler: false).HandleAsync(Id, new PluginPageRequest { PageKey = "main", Method = "GET", Path = "" }));

    [Fact]
    public async Task HandleAsync_AHandlerAnsweringNull_Throws()
    {
        _handler.HandleAsync(Arg.Any<PluginPageRequest>(), Arg.Any<CancellationToken>()).Returns((PluginPageResponse)null!);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service().HandleAsync(Id, new PluginPageRequest { PageKey = "main", Method = "GET", Path = "" }));
    }
}
