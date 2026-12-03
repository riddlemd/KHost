using System.Reflection;
using KHost.UserInterface.Services;

namespace KHost.UnitTests.UserInterface.Services;

public class AppInfoServiceTests
{
    private readonly AppInfoService _service = new();

    // The release build passes -p:Version=<x.y.z>, which lands in the informational version. The
    // AssemblyVersion is pinned in the csproj and never changes, so it can't be what the About page shows.
    [Fact]
    public void Version_IsTheBuiltVersion_WithoutTheCommitSuffix()
    {
        var informational = typeof(AppInfoService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        Assert.Equal(informational.Split('+')[0], _service.Version);
        Assert.DoesNotContain("+", _service.Version);
    }

    [Fact]
    public void LicenseText_StartsWithTheFirstLineOfLICENSE()
    {
        Assert.StartsWith("KHost", _service.LicenseText);
    }

    [Fact]
    public void LicenseName_IsThePolyFormShieldHeading()
    {
        Assert.Equal("PolyForm Shield License 1.0.0", _service.LicenseName);
    }

    [Fact]
    public void Copyright_NamesTheAuthor()
    {
        Assert.Contains("Michael Riddle", _service.Copyright);
        Assert.StartsWith("Copyright", _service.Copyright);
    }

    [Fact]
    public void ThirdPartyNotices_StartsWithTheFirstLineOfTheNoticesFile()
    {
        Assert.StartsWith("# Third-Party Notices", _service.ThirdPartyNotices);
    }

    [Fact]
    public void ThirdPartyNotices_ListsAKnownComponent()
    {
        Assert.Contains("FFMpegCore", _service.ThirdPartyNotices);
    }

    [Fact]
    public void ReferencedLicenses_EachHaveNonEmptyText()
    {
        Assert.Single(_service.ReferencedLicenses);
        Assert.All(_service.ReferencedLicenses, license => Assert.False(string.IsNullOrWhiteSpace(license.Text)));
    }

    [Fact]
    public void ReferencedLicenses_TextsMatchTheirNamedLicense()
    {
        Assert.Contains(_service.ReferencedLicenses, l => l.Name.Contains("Apache") && l.Text.Contains("Apache License"));
    }

    [Fact]
    public void RepositoryUrl_MatchesTheCsprojsRepositoryUrl()
    {
        // Same URL `git remote get-url origin` resolves to (https://github.com/riddlemd/KHost.git),
        // minus the .git suffix, verified against the csproj's <RepositoryUrl>, not hardcoded here.
        Assert.Equal("https://github.com/riddlemd/KHost", _service.RepositoryUrl);
    }

    [Fact]
    public void IssuesUrl_IsTheRepositoryUrlPlusIssues()
    {
        Assert.Equal(_service.RepositoryUrl + "/issues", _service.IssuesUrl);
    }

    [Fact]
    public void WikiUrl_IsTheRepositoryUrlPlusWiki()
    {
        Assert.Equal(_service.RepositoryUrl + "/wiki", _service.WikiUrl);
    }

    [Fact]
    public void ContributingUrl_PointsAtCONTRIBUTINGOnTheDefaultBranch()
    {
        Assert.Equal(_service.RepositoryUrl + "/blob/master/CONTRIBUTING.md", _service.ContributingUrl);
    }
}
