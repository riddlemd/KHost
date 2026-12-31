using KHost.Abstractions.Models.Plugins;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>A page's addresses, and the token and API address written into each document it is served.</summary>
public class PluginPagesTests
{
    private const string Meta = "<meta name=\"khost-page-token\" content=\"TOKEN\"><meta name=\"khost-page-api\" content=\"/api/\">";

    [Fact]
    public void Addresses_AreUnderThePluginsPagesRoute()
    {
        var page = new PluginPage("offline", "Offline", "/x/web", "app/index.html", null);

        Assert.Equal("/plugins/abc/pages/offline/app/index.html", PluginPages.UrlFor("abc", page));
        Assert.Equal("/plugins/abc/pages/offline/api/", PluginPages.ApiFor("abc", "offline"));
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><head><title>T</title></head></html>", "<!DOCTYPE html><html><head>" + Meta + "<title>T</title></head></html>")]
    [InlineData("<html><HEAD lang=\"en\">x</HEAD></html>", "<html><HEAD lang=\"en\">" + Meta + "x</HEAD></html>")]
    [InlineData("<!doctype html>\n<body>x</body>", "<!doctype html>" + Meta + "\n<body>x</body>")]
    [InlineData("<p>x</p>", Meta + "<p>x</p>")]
    [InlineData("<html><header>x</header><head></head>", "<html><header>x</header><head>" + Meta + "</head>")]
    public void WithPageMeta_WritesThemIntoTheHead(string html, string expected)
        => Assert.Equal(expected, PluginPages.WithPageMeta(html, "TOKEN", "/api/"));

    [Fact]
    public void WithPageMeta_WritesThemOnceAtTheFirstHead()
    {
        var html = PluginPages.WithPageMeta("<head></head><template><head></head></template>", "TOKEN", "/api/");

        Assert.Equal(1, html.Split("khost-page-token").Length - 1);
        Assert.StartsWith("<head>" + Meta, html);
    }
}
