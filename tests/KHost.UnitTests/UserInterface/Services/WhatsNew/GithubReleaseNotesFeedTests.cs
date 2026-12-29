using System.Net;
using System.Text;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Release = KHost.UserInterface.Services.WhatsNew.GithubReleaseNotesFeed.GithubRelease;

namespace KHost.UnitTests.UserInterface.Services.WhatsNew;

public class GithubReleaseNotesFeedTests
{
    private static Release R(string tag, bool prerelease = false, bool draft = false, string body = "## What's new\n\nHello.")
        => new(tag, $"https://github.com/riddlemd/KHost/releases/tag/{tag}", body, draft, prerelease);

    private static readonly Release[] Releases =
    [
        R("v2.9.0-beta.1", prerelease: true),
        R("v2.8.0"),
        R("v2.8.0-beta.2", prerelease: true),
        R("v2.7.0"),
        R("v2.6.0"),
        R("v2.10.0", draft: true),
        R("not-a-version"),
    ];

    private static string[] Versions(IReadOnlyList<ReleaseNotes> notes) => [.. notes.Select(n => n.Version)];

    [Fact]
    public void Select_TakesEveryReleaseAfterFromUpToTo_NewestFirst()
    {
        var notes = GithubReleaseNotesFeed.Select(Releases, new WhatsNewRange("2.6.0", "2.8.0"), includeTestBuilds: false);

        Assert.Equal(["2.8.0", "2.7.0"], Versions(notes));
        Assert.Equal("https://github.com/riddlemd/KHost/releases/tag/v2.8.0", notes[0].PageUrl);
        Assert.Single(notes[0].Blocks);
    }

    [Fact]
    public void Select_WithNoFrom_TakesToAlone()
        => Assert.Equal(["2.7.0"], Versions(GithubReleaseNotesFeed.Select(Releases, new WhatsNewRange(null, "2.7.0"), false)));

    [Fact]
    public void Select_TestBuilds_OnlyForTheTestChannel()
    {
        var range = new WhatsNewRange("2.7.0", "2.9.0-beta.1");

        Assert.Equal(["2.8.0"], Versions(GithubReleaseNotesFeed.Select(Releases, range, includeTestBuilds: false)));
        Assert.Equal(["2.9.0-beta.1", "2.8.0", "2.8.0-beta.2"], Versions(GithubReleaseNotesFeed.Select(Releases, range, includeTestBuilds: true)));
    }

    [Fact]
    public void Select_NeverTakesADraft()
        => Assert.Empty(GithubReleaseNotesFeed.Select(Releases, new WhatsNewRange(null, "2.10.0"), true));

    [Fact]
    public void Select_AVersionWithNoRelease_TakesNothing()
        => Assert.Empty(GithubReleaseNotesFeed.Select(Releases, new WhatsNewRange(null, "2.7.5"), false));

    [Fact]
    public async Task ReadAsync_AsksGitHubForTheRepositorysReleases()
    {
        var handler = new Handler(HttpStatusCode.OK, """
            [{"tag_name":"v2.7.0","html_url":"https://github.com/riddlemd/KHost/releases/tag/v2.7.0","body":"## What's new\n\n- One.","draft":false,"prerelease":false}]
            """);
        var feed = Feed(handler);

        var notes = await feed.ReadAsync(new WhatsNewRange(null, "2.7.0"), false, TestContext.Current.CancellationToken);

        Assert.Equal("https://api.github.com/repos/riddlemd/KHost/releases?per_page=100", handler.Asked?.ToString());
        Assert.Equal(["2.7.0"], Versions(notes));
        Assert.IsType<NotesList>(Assert.Single(notes[0].Blocks));
    }

    [Fact]
    public async Task ReadAsync_GitHubRefusing_Throws()
    {
        var feed = Feed(new Handler(HttpStatusCode.Forbidden, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            feed.ReadAsync(new WhatsNewRange(null, "2.7.0"), false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ReleasePageUrl_IsTheReleasesTagPage()
        => Assert.Equal("https://github.com/riddlemd/KHost/releases/tag/v2.7.0", Feed(new Handler(HttpStatusCode.OK, "[]")).ReleasePageUrl("2.7.0"));

    private static GithubReleaseNotesFeed Feed(Handler handler)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(GithubReleaseNotesFeed.HttpClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var appInfo = Substitute.For<IAppInfoService>();
        appInfo.RepositoryUrl.Returns("https://github.com/riddlemd/KHost");
        return new GithubReleaseNotesFeed(factory, appInfo);
    }

    private sealed class Handler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
