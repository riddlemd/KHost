using System.Text.Json;
using KHost.UserInterface.Services;
using Velopack.Logging;
using Velopack.Sources;

namespace KHost.UnitTests.UserInterface.Services;

// Velopack's own GitHub reader takes the newest ten releases and only then drops test builds, so ten test builds
// in a row would hide every stable release from a stable copy. This reader looks further back first.
public class GithubReleasesSourceTests
{
    private const string Repo = "https://github.com/riddlemd/KHost";

    [Fact]
    public async Task Stable_ManyTestBuildsAboveTheLastStableRelease_StillFindsIt()
    {
        var github = new FakeGitHub(testBuilds: 12);
        var source = new GithubReleasesSource(Repo, includeTestBuilds: false, github);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "KHost.App", "win");

        Assert.Equal(["2.3.1"], feed.Assets.Select(a => a.Version.ToString()));
    }

    [Fact]
    public async Task Test_ReadsTestBuildsAndStableReleasesAlike()
    {
        var github = new FakeGitHub(testBuilds: 3);
        var source = new GithubReleasesSource(Repo, includeTestBuilds: true, github);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "KHost.App", "win");

        Assert.Equal(
            ["2.4.0-beta.3", "2.4.0-beta.2", "2.4.0-beta.1", "2.3.1"],
            feed.Assets.Select(a => a.Version.ToString()));
    }

    /// <summary>Each release read costs a download of its update list, so only the newest ten that apply are
    /// read, as Velopack's own reader does (and ten is how many small updates it will chain).</summary>
    [Fact]
    public async Task Test_ReadsNoMoreThanTheNewestTenReleases()
    {
        var github = new FakeGitHub(testBuilds: 30);
        var source = new GithubReleasesSource(Repo, includeTestBuilds: true, github);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "KHost.App", "win");

        Assert.Equal(GithubReleasesSource.MostReleasesRead, feed.Assets.Length);
        Assert.Equal(GithubReleasesSource.MostReleasesRead, github.UpdateListsFetched);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsTestBuilds_OnlyOnTheTestChannel(bool includeTestBuilds)
        => Assert.Equal(includeTestBuilds, new GithubReleasesSource(Repo, includeTestBuilds).Prerelease);

    /// <summary>GitHub's release list, newest first, honouring <c>per_page</c>: test builds on top, then one
    /// stable release. Each release carries its own Windows update list naming its one version.</summary>
    private sealed class FakeGitHub(int testBuilds) : IFileDownloader
    {
        public int UpdateListsFetched { get; private set; }

        private IEnumerable<(string Version, bool Test, DateTime Published)> Releases()
        {
            var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            for (var i = testBuilds; i >= 1; i--)
                yield return ($"2.4.0-beta.{i}", true, at.AddDays(i));
            yield return ("2.3.1", false, at);
        }

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            var perPage = int.Parse(query["per_page"] ?? "30");

            var page = Releases().Take(perPage).Select(r => new
            {
                name = r.Version,
                prerelease = r.Test,
                published_at = r.Published,
                assets = new[]
                {
                    new { name = "releases.win.json", browser_download_url = $"https://example.test/{r.Version}/releases.win.json", url = "" },
                },
            });

            return Task.FromResult(JsonSerializer.Serialize(page));
        }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            UpdateListsFetched++;
            var version = new Uri(url).Segments[1].TrimEnd('/');
            var list = new
            {
                Assets = new[]
                {
                    new { PackageId = "KHost.App", Version = version, Type = "Full", FileName = $"KHost.App-{version}-full.nupkg", SHA1 = "00", SHA256 = "00", Size = 1 },
                },
            };
            return Task.FromResult(JsonSerializer.SerializeToUtf8Bytes(list));
        }

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
            => throw new NotSupportedException();
    }
}
