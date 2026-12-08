using System.Text.Json;
using Velopack.Sources;

namespace KHost.UserInterface.Services;

/// <summary>Velopack's GitHub reader, made to look far enough back that test builds can't hide stable releases.</summary>
/// <remarks>Velopack (1.2.161) asks GitHub for the newest ten releases and only then drops the test builds
/// (prereleases) a stable copy doesn't want, so ten test builds in a row would leave a stable copy finding nothing.
/// This asks for <see cref="ReleasesAsked"/>, drops what this channel doesn't take, then keeps the newest
/// <see cref="MostReleasesRead"/>: each one kept costs a download of its update list, and ten is as many small
/// updates as Velopack will chain before falling back to the full package anyway.</remarks>
internal sealed class GithubReleasesSource(string repoUrl, bool includeTestBuilds, IFileDownloader? downloader = null)
    : GithubSource(repoUrl, accessToken: null, prerelease: includeTestBuilds, downloader)
{
    /// <summary>How many releases are asked of GitHub: one page, as many as it gives at once.</summary>
    internal const int ReleasesAsked = 100;

    /// <summary>How many releases' update lists are read.</summary>
    internal const int MostReleasesRead = 10;

    protected override async Task<GithubRelease[]> GetReleases(bool includePrereleases)
    {
        var url = new Uri(GetApiBaseUrl(RepoUri), $"repos{RepoUri.AbsolutePath}/releases?per_page={ReleasesAsked}&page=1");
        var json = await Downloader.DownloadString(url.ToString(), GetRequestHeaders("application/vnd.github.v3+json"))
            .ConfigureAwait(false);

        var releases = JsonSerializer.Deserialize<GithubRelease[]>(json) ?? [];

        return releases
            .OrderByDescending(r => r.PublishedAt)
            .Where(r => includePrereleases || !r.Prerelease)
            .Take(MostReleasesRead)
            .ToArray();
    }
}
