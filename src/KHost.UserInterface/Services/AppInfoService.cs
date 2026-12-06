using System.Reflection;

namespace KHost.UserInterface.Services;

public sealed class AppInfoService : IAppInfoService
{
    // Matches the LogicalName each file is embedded under in KHost.UserInterface.csproj.
    private const string ResourcePrefix = "legal/";

    public string Version { get; }
    public string Copyright { get; }
    public string LicenseName { get; }
    public string LicenseText { get; }
    public string ThirdPartyNotices { get; }
    public IReadOnlyList<ReferencedLicense> ReferencedLicenses { get; }
    public string RepositoryUrl { get; }
    public string IssuesUrl { get; }
    public string WikiUrl { get; }
    public string ContributingUrl { get; }

    public AppInfoService()
    {
        var assembly = Assembly.GetExecutingAssembly();

        // The version the build was given (-p:Version=x.y.z in a release), without the "+<commit>"
        // the SDK appends. AssemblyVersion is pinned in the csproj, so it never tracks releases.
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Version = informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "_ERROR_";

        LicenseText = ReadResource(assembly, "LICENSE");
        ThirdPartyNotices = ReadResource(assembly, "THIRD-PARTY-NOTICES.md");

        Copyright = ExtractCopyright(LicenseText);
        LicenseName = ExtractLicenseName(LicenseText);

        ReferencedLicenses =
        [
            new ReferencedLicense("Apache License 2.0", ReadResource(assembly, "Apache-2.0.txt")),
        ];

        // The csproj's RepositoryUrl becomes an AssemblyMetadataAttribute automatically: the same
        // URL `git remote get-url origin` gives, minus .git, and it resolves with no repo checked out.
        RepositoryUrl = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value ?? "";

        // GitHub gives every repository these paths for free; no separate metadata to keep in sync.
        IssuesUrl = RepositoryUrl.Length > 0 ? $"{RepositoryUrl}/issues" : "";
        WikiUrl = RepositoryUrl.Length > 0 ? $"{RepositoryUrl}/wiki" : "";
        // "main" is this repo's default branch (git ls-remote --symref origin HEAD). It is not derivable
        // from build metadata, so it needs updating by hand if that branch is renamed; so does
        // .github/ISSUE_TEMPLATE/config.yml.
        ContributingUrl = RepositoryUrl.Length > 0 ? $"{RepositoryUrl}/blob/main/CONTRIBUTING.md" : "";
    }

    // Read from LICENSE itself rather than hardcoded here, so the page can't drift from the file.
    private static string ExtractCopyright(string licenseText)
        => licenseText
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("Copyright", StringComparison.Ordinal))
            ?? "";

    // The Markdown heading above the license body, e.g. "# PolyForm Shield License 1.0.0".
    private static string ExtractLicenseName(string licenseText)
        => licenseText
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal))?[2..]
            ?? "";

    private static string ReadResource(Assembly assembly, string fileName)
    {
        using var stream = assembly.GetManifestResourceStream(ResourcePrefix + fileName)
            ?? throw new InvalidOperationException($"Embedded legal resource '{fileName}' is missing.");

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
