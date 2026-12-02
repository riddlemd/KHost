using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Logging.Abstractions;
using Riftway;

namespace KHost.UnitTests.UserInterface.Startup;

public sealed class NativeShellTests
{
    [Fact]
    public void Given_APageThatTitlesItself_When_TheConsoleWindowHearsTheNewTitle_Then_TheWindowKeepsItsOwn()
    {
        // Given
        var update = new PageTitleUpdatedEventArgs("KHost: Hosting Dashboard");

        // When
        NativeShell.KeepAppTitle(null, update);

        // Then
        Assert.True(update.Cancel);
    }

    [Theory]
    [InlineData("https://lrclib.net/song/1")]
    [InlineData("http://example.com/")]
    public void OpenInBrowser_AWebLink_OpensInTheBrowserAndNoWindow(string url)
    {
        var links = Substitute.For<IExternalLinkService>();

        var response = NativeShell.OpenInBrowser(Details(url), links, NullLogger.Instance);

        links.Received(1).Open(url);
        Assert.False(response.IsAllowed);
    }

    /// <summary>The OS shell runs what it is handed: a page link naming a file or another scheme
    /// must never reach it.</summary>
    [Theory]
    [InlineData("file:///Applications/Calculator.app")]
    [InlineData("ms-settings:privacy")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    public void OpenInBrowser_AnythingButAWebLink_IsRefused(string url)
    {
        var links = Substitute.For<IExternalLinkService>();

        var response = NativeShell.OpenInBrowser(Details(url), links, NullLogger.Instance);

        links.DidNotReceiveWithAnyArgs().Open(default!);
        Assert.False(response.IsAllowed);
    }

    private static WindowOpenDetails Details(string url) => new(url, "", "", WindowOpenDisposition.ForegroundTab);
}
