using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Plugins;

namespace KHost.UnitTests.Domain.Services.Plugins;

/// <summary>Which file of a page folder a request names. Every name is taken as hostile: only plain names of the
/// served types, inside the folder, past no link, are ever a file.</summary>
public sealed class PluginPageFilesTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-page-files-");
    private readonly PluginPage _page;

    public PluginPageFilesTests()
    {
        var plugin = Directory.CreateDirectory(Path.Combine(_root.FullName, "plugin")).FullName;
        File.WriteAllText(Path.Combine(plugin, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(plugin, "Plugin.dll"), "code");
        // Beside the page folder, of a type pages may ship: a climb out must still not reach it.
        File.WriteAllText(Path.Combine(plugin, "secret.js"), "secret()");
        File.WriteAllText(Path.Combine(_root.FullName, "outside.html"), "<html>outside</html>");
        var web = Directory.CreateDirectory(Path.Combine(plugin, "web")).FullName;
        File.WriteAllText(Path.Combine(web, "index.html"), "<html></html>");
        Directory.CreateDirectory(Path.Combine(web, "assets"));
        File.WriteAllText(Path.Combine(web, "assets", "app.js"), "run()");
        File.WriteAllText(Path.Combine(web, "notes.txt"), "notes");
        _page = new PluginPage("main", "Main", web, "index.html", null);
    }

    public void Dispose()
    {
        // A loaded plugin's assembly stays locked until the process ends.
        try { _root.Delete(recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    [Theory]
    [InlineData("index.html", "index.html")]
    [InlineData("assets/app.js", "assets/app.js")]
    [InlineData("INDEX.HTML", "index.html")]
    public void Resolve_APlainNameInTheFolder_IsThatFile(string requested, string expected)
    {
        var path = PluginPageFiles.Resolve(_page, requested);

        Assert.NotNull(path);
        Assert.Equal(Path.GetFullPath(Path.Combine(_page.Folder, expected)), path, ignoreCase: !OperatingSystem.IsLinux());
    }

    [Theory]
    [InlineData("../manifest.json")]
    [InlineData("../Plugin.dll")]
    [InlineData("../secret.js")]
    [InlineData("../../outside.html")]
    [InlineData("assets/../../secret.js")]
    [InlineData("..\\secret.js")]
    [InlineData("assets\\..\\..\\secret.js")]
    [InlineData("../web/index.html")]
    [InlineData("assets/../../manifest.json")]
    [InlineData("..\\manifest.json")]
    [InlineData("assets\\..\\..\\Plugin.dll")]
    [InlineData("%2e%2e/manifest.json")]
    [InlineData("..%2fmanifest.json")]
    [InlineData("..%5cmanifest.json")]
    [InlineData("./index.html")]
    [InlineData("assets//app.js")]
    [InlineData("/index.html")]
    [InlineData("\\index.html")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("\\\\server\\share\\index.html")]
    [InlineData("//server/share/index.html")]
    [InlineData("index.html\0.png")]
    [InlineData("index.html:stream")]
    [InlineData("index.html ")]
    [InlineData(" index.html")]
    [InlineData("in dex.html")]
    [InlineData("ïndex.html")]
    [InlineData(".index.html")]
    [InlineData("assets/.app.js")]
    [InlineData("")]
    [InlineData(null)]
    public void Resolve_ANameThatLeavesTheFolderOrIsNotPlain_IsNothing(string? requested)
        => Assert.Null(PluginPageFiles.Resolve(_page, requested));

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("manifest.json")]
    [InlineData("index.htm")]
    [InlineData("app.js.map")]
    [InlineData("index")]
    public void Resolve_AFileOfAnUnservedType_IsNothing(string requested)
    {
        File.WriteAllText(Path.Combine(_page.Folder, requested), "x");

        Assert.Null(PluginPageFiles.Resolve(_page, requested));
    }

    [Fact]
    public void Resolve_AMissingFile_IsNothing()
        => Assert.Null(PluginPageFiles.Resolve(_page, "gone.html"));

    [Fact]
    public void Resolve_AFileLargerThanAWholePage_IsNothing()
    {
        using (var file = File.Create(Path.Combine(_page.Folder, "huge.png")))
            file.SetLength(PluginPage.MaxTotalBytes + 1);

        Assert.Null(PluginPageFiles.Resolve(_page, "huge.png"));
    }

    [Fact]
    public void Resolve_AFileThatIsALinkToOutside_IsNothing()
    {
        var outside = Path.Combine(_root.FullName, "outside.js");
        File.WriteAllText(outside, "secret()");
        File.CreateSymbolicLink(Path.Combine(_page.Folder, "linked.js"), outside);

        Assert.Null(PluginPageFiles.Resolve(_page, "linked.js"));
    }

    [Fact]
    public void Resolve_AFileUnderAFolderThatIsALink_IsNothing()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "app.js"), "secret()");
        Directory.CreateSymbolicLink(Path.Combine(_page.Folder, "linked"), outside);

        Assert.Null(PluginPageFiles.Resolve(_page, "linked/app.js"));
    }

    [Theory]
    [InlineData("index.html", true)]
    [InlineData("a/b/c.css", true)]
    [InlineData("font.woff2", true)]
    [InlineData("logo.svg", true)]
    [InlineData("logo.PNG", true)]
    [InlineData("my_page-2.v1.js", true)]
    [InlineData("logo.gif", false)]
    [InlineData("a/../b.js", false)]
    [InlineData("a/1/2/3/4/5/6/7/8.js", false)]
    public void IsServableName_TakesPlainNamesOfTheServedTypes(string name, bool expected)
        => Assert.Equal(expected, PluginPageFiles.IsServableName(name));

    [Fact]
    public void ContentTypes_AreTheAgreedSix()
        => Assert.Equal([".css", ".html", ".js", ".png", ".svg", ".woff2"], PluginPage.ContentTypes.Keys.Order());
}
