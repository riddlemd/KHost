using Bunit;
using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Messaging;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A plugin's page in a dialog: an iframe on the console's origin, sized, titled and closed by what the
/// page posts (checked once in plugin-page-dialog.js and again here), told when the theme changes.</summary>
public class PluginPageDialogTests : BunitContext
{
    private const string Id = "5a3e0000-0000-4000-8000-00000000a9e1";
    private static readonly PluginPage Page = new("counter", "Sample counter", "/plugins/sample/web", "index.html", "123");

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly BunitJSModuleInterop _module;
    private int _closes;

    public PluginPageDialogTests()
    {
        this.AddKHostTestDefaults(broker: _broker);
        JSInterop.Mode = JSRuntimeMode.Loose;
        _module = JSInterop.SetupModule("/js/plugin-page-dialog.js");
        _module.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<PluginPageDialog> Render(PluginPage? page = null)
        => Render<PluginPageDialog>(parameters => parameters
            .Add(p => p.IsOpen, true)
            .Add(p => p.PluginId, Id)
            .Add(p => p.Page, page ?? Page)
            .Add(p => p.OnClose, EventCallback.Factory.Create(this, () => _closes++)));

    [Fact]
    public void Render_FramesThePageOnTheConsolesOwnOrigin_TitledByItsManifest()
    {
        var cut = Render();

        var frame = cut.Find("iframe.kh-plugin-page__frame");
        Assert.Equal($"/plugins/{Id}/pages/counter/index.html", frame.GetAttribute("src"));
        Assert.Equal("Sample counter", frame.GetAttribute("title"));
        Assert.Contains("Sample counter", cut.Find(".kh-dialog__header").TextContent);
        Assert.Equal($"--kh-plugin-page-height: {PluginPageDialog.StartHeight}px", frame.GetAttribute("style"));
        Assert.Contains("kh-plugin-page-dialog", cut.Find(".kh-dialog").ClassName);
    }

    /// <summary>The script hands the posts back by method name; nameof on this side, so a rename can't break it.</summary>
    [Fact]
    public void Render_AttachesTheFrameWithTheMethodsThePostsCall()
    {
        Render();

        var attach = _module.VerifyInvoke("attach");
        var methods = attach.Arguments[2]!;
        Assert.Equal(nameof(PluginPageDialog.OnPageResized), methods.GetType().GetProperty("resize")!.GetValue(methods));
        Assert.Equal(nameof(PluginPageDialog.OnPageTitled), methods.GetType().GetProperty("title")!.GetValue(methods));
        Assert.Equal(nameof(PluginPageDialog.OnPageClosedAsync), methods.GetType().GetProperty("close")!.GetValue(methods));
    }

    [Theory]
    [InlineData(600, 600)]
    [InlineData(600.2, 601)]
    [InlineData(10, PluginPageDialog.MinHeight)]
    [InlineData(-5, PluginPageDialog.MinHeight)]
    [InlineData(1e9, PluginPageDialog.MaxHeight)]
    public void OnPageResized_SizesTheFrameWithinBounds(double asked, int expected)
    {
        var cut = Render();

        cut.InvokeAsync(() => cut.Instance.OnPageResized(asked));

        Assert.Equal($"--kh-plugin-page-height: {expected}px", cut.Find("iframe").GetAttribute("style"));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void OnPageResized_ANumberThatIsNot_IsIgnored(double asked)
    {
        var cut = Render();

        cut.InvokeAsync(() => cut.Instance.OnPageResized(asked));

        Assert.Equal($"--kh-plugin-page-height: {PluginPageDialog.StartHeight}px", cut.Find("iframe").GetAttribute("style"));
    }

    [Fact]
    public void OnPageTitled_RetitlesTheDialog_AndABlankTitlePutsTheManifestsBack()
    {
        var cut = Render();

        cut.InvokeAsync(() => cut.Instance.OnPageTitled("  Offline songs (12)  "));
        Assert.Contains("Offline songs (12)", cut.Find(".kh-dialog__header").TextContent);

        cut.InvokeAsync(() => cut.Instance.OnPageTitled("   "));
        Assert.Contains("Sample counter", cut.Find(".kh-dialog__header").TextContent);
    }

    /// <summary>Drawn as text (Blazor escapes it), and no longer than a title.</summary>
    [Fact]
    public void OnPageTitled_MarkupIsText_AndALongTitleIsCut()
    {
        var cut = Render();

        cut.InvokeAsync(() => cut.Instance.OnPageTitled("<img src=x onerror=alert(1)>" + new string('a', 400)));

        Assert.Empty(cut.FindAll(".kh-dialog__header img"));
        Assert.Equal(PluginPageDialog.MaxTitleLength, cut.Instance._title.Length);
    }

    [Fact]
    public async Task OnPageClosedAsync_ClosesTheDialog()
    {
        var cut = Render();

        await cut.InvokeAsync(cut.Instance.OnPageClosedAsync);

        Assert.Equal(1, _closes);
    }

    [Fact]
    public void ThemeChanged_TellsThePage()
    {
        Render();

        _broker.Announce(new ThemeChanged());

        _module.VerifyInvoke("notifyTheme");
    }

    [Fact]
    public async Task Dispose_DetachesTheFrame_AndHearsNoMoreThemes()
    {
        var cut = Render();

        await cut.Instance.DisposeAsync();
        _broker.Announce(new ThemeChanged());

        _module.VerifyInvoke("detach");
        _module.VerifyNotInvoke("notifyTheme");
    }

    [Fact]
    public void TabLink_InABrowserTab_IsTheSameAddress()
    {
        var cut = Render();

        var link = cut.Find("a.kh-plugin-page__tab-link");
        Assert.Equal($"/plugins/{Id}/pages/counter/index.html", link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
    }

    /// <summary>The window opens only web addresses in the browser, so there the link is the host's own.</summary>
    [Fact]
    public void TabLink_InTheWindow_IsTheHostsWebAddress()
    {
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection([new(Program.NativeShellKey, "True")]).Build());
        Services.AddSingleton(Options(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://localhost:5251/" }));

        var cut = Render();

        Assert.Equal($"http://localhost:5251/plugins/{Id}/pages/counter/index.html", cut.Find("a.kh-plugin-page__tab-link").GetAttribute("href"));
    }

    private static IOptionsMonitor<T> Options<T>(T value)
    {
        var monitor = Substitute.For<IOptionsMonitor<T>>();
        monitor.CurrentValue.Returns(value);
        return monitor;
    }
}
