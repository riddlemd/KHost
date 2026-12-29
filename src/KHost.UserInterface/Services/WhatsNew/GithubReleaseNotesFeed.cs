using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>Where the release notes are read from.</summary>
public interface IReleaseNotesFeed
{
    /// <summary>The notes of every release in <paramref name="range"/>, newest first. Throws when the
    /// notes can't be read (no internet, GitHub refusing).</summary>
    Task<IReadOnlyList<ReleaseNotes>> ReadAsync(WhatsNewRange range, bool includeTestBuilds, CancellationToken cancellationToken = default);

    /// <summary>The release's page on GitHub, for "Read on GitHub".</summary>
    string ReleasePageUrl(string version);
}

/// <summary>Reads release notes from KHost's GitHub releases: the notes written for the release page
/// are the ones the console shows, so they're written once.</summary>
/// <remarks>Asked only when "What's new" opens, never at startup, and unauthenticated (GitHub allows
/// 60 requests an hour per address). A video in the notes is GitHub's own address for it, which hands
/// out a fresh link to the file each time it's played, so a dialog left open doesn't go stale.</remarks>
public sealed class GithubReleaseNotesFeed(IHttpClientFactory httpClientFactory, IAppInfoService appInfo) : IReleaseNotesFeed
{
    public const string HttpClientName = "release-notes";

    /// <summary>One page, as many releases as GitHub gives at once: far more than ten updates back.</summary>
    internal const int ReleasesAsked = 100;

    internal sealed record GithubRelease(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease);

    public async Task<IReadOnlyList<ReleaseNotes>> ReadAsync(WhatsNewRange range, bool includeTestBuilds, CancellationToken cancellationToken = default)
    {
        var (owner, repository) = Repository();
        var url = $"https://api.github.com/repos/{owner}/{repository}/releases?per_page={ReleasesAsked}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var releases = await JsonSerializer.DeserializeAsync<List<GithubRelease>>(stream, cancellationToken: cancellationToken) ?? [];

        return Select(releases, range, includeTestBuilds);
    }

    public string ReleasePageUrl(string version) => $"{appInfo.RepositoryUrl}/releases/tag/v{version}";

    /// <summary>The releases a range covers, newest first: after <see cref="WhatsNewRange.From"/> up to
    /// <see cref="WhatsNewRange.To"/>, or <see cref="WhatsNewRange.To"/> alone when the old version
    /// isn't known. Drafts never; test builds only for a copy on the Test channel.</summary>
    internal static IReadOnlyList<ReleaseNotes> Select(IEnumerable<GithubRelease> releases, WhatsNewRange range, bool includeTestBuilds)
    {
        if (!ReleaseVersion.TryParse(range.To, out var to)) return [];
        var hasFrom = ReleaseVersion.TryParse(range.From, out var from);

        return releases
            .Where(r => !r.Draft && (includeTestBuilds || !r.Prerelease))
            .Select(r => (Release: r, Ok: ReleaseVersion.TryParse(r.TagName, out var v), Version: v))
            .Where(r => r.Ok && r.Version <= to && (hasFrom ? r.Version > from : r.Version.CompareTo(to) == 0))
            .OrderByDescending(r => r.Version)
            .Select(r => new ReleaseNotes(
                r.Version.ToString(),
                r.Release.HtmlUrl ?? "",
                ReleaseNotesReader.WhatsNew(r.Release.Body)))
            .ToList();
    }

    private (string Owner, string Repository) Repository()
    {
        // https://github.com/<owner>/<repository>, from the build's RepositoryUrl.
        var parts = new Uri(appInfo.RepositoryUrl).AbsolutePath.Trim('/').Split('/');
        if (parts.Length < 2) throw new InvalidOperationException($"No GitHub repository in '{appInfo.RepositoryUrl}'.");
        return (parts[0], parts[1]);
    }
}
