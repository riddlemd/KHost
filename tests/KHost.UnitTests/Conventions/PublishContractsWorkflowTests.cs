using System.Text.RegularExpressions;
using KHost.UnitTests.Domain.Services.Visualizations;

namespace KHost.UnitTests.Conventions;

/// <summary>A version pushed to nuget.org can never be replaced, and nothing on nuget.org's side
/// checks which branch the run came from, so the workflow alone decides what gets published.</summary>
public partial class PublishContractsWorkflowTests
{
    private static readonly string[] Lines = File.ReadAllLines(Path.Combine(
        VisualizerPresetServiceTests.RepositoryRoot(), ".github", "workflows", "publish-contracts.yml"));

    /// <summary>A tag push publishes; a manual run only with "push" on and from a tag, where the pack
    /// job has checked the tag against ContractsVersion. A manual dry run (push off) on the tag, or a
    /// manual run on a branch, must never publish.</summary>
    [Fact]
    public void ThePushJob_RunsOnlyForATagPush_OrAManualPushFromATag()
        => Assert.Equal("github.event_name == 'push' || (inputs.push && github.ref_type == 'tag')", JobLine("push", "if"));

    /// <summary>The login step is handed the job's id-token and returns the publish key: a tag the
    /// action's owner can move would run whatever it points at next with both.</summary>
    [Fact]
    public void TheNuGetLogin_IsPinnedToACommit()
        => Assert.Matches(@"^\s+uses: NuGet/login@[0-9a-f]{40} # v\S+$", Assert.Single(Lines, l => l.Contains("NuGet/login@", StringComparison.Ordinal)));

    /// <summary>nuget.org answers 409 for an existing id and version whatever the bytes, so --skip-duplicate on a
    /// first attempt would let a tag moved onto new code publish nothing under a green run. It is passed only when
    /// <c>github.run_attempt</c> is above 1, and never on the push command itself.</summary>
    [Fact]
    public void ThePush_SkipsDuplicatesOnlyOnARerun()
    {
        var code = Lines.Where(l => !l.TrimStart().StartsWith('#')).ToArray();
        var skip = Assert.Single(code, l => l.Contains("--skip-duplicate", StringComparison.Ordinal));

        Assert.Equal("if [ \"$RUN_ATTEMPT\" -gt 1 ]; then skip=(--skip-duplicate); fi", skip.Trim());
        Assert.Contains(code, l => l.Trim() == "RUN_ATTEMPT: ${{ github.run_attempt }}");
        Assert.Contains(code, l => l.Contains("\"${skip[@]}\"", StringComparison.Ordinal));
    }

    /// <summary>The packages a plugin restores carry their symbols (embedded, so no .snupkg to publish) and a README,
    /// and no schema under <c>content/</c>, which a PackageReference ignores.</summary>
    [Theory]
    [InlineData("KHost.Abstractions")]
    [InlineData("KHost.Common")]
    public void ThePackedProject_EmbedsItsSymbols_ShipsAReadme_AndPacksNoContent(string project)
    {
        var folder = Path.Combine(VisualizerPresetServiceTests.RepositoryRoot(), "src", project);
        var csproj = File.ReadAllText(Path.Combine(folder, project + ".csproj"));

        Assert.Contains("<DebugType>embedded</DebugType>", csproj);
        Assert.Contains("<PackageReadmeFile>README.md</PackageReadmeFile>", csproj);
        Assert.Contains("<None Include=\"README.md\" Pack=\"true\" PackagePath=\"/\" />", csproj);
        Assert.DoesNotContain("PackagePath=\"content\"", csproj);
        Assert.Contains("https://github.com/riddlemd/KHost/wiki/Plugins", File.ReadAllText(Path.Combine(folder, "README.md")));
    }

    /// <summary>A local pack of a version nuget.org lists would be a second, different copy of it.</summary>
    [Fact]
    public void ThePackScript_RefusesAPublishedVersion_UnlessToldToSkipTheCheck()
    {
        var script = File.ReadAllText(Path.Combine(VisualizerPresetServiceTests.RepositoryRoot(), "build", "pack-contracts.sh"));

        Assert.Contains("https://api.nuget.org/v3-flatcontainer/$lower/index.json", script);
        Assert.Contains("--offline", script);
        Assert.Contains("KHOST_PACK_OFFLINE", script);
        Assert.Contains("Bump <ContractsVersion>", script);
    }

    private static string JobLine(string job, string key)
    {
        var jobs = Array.IndexOf(Lines, "jobs:");
        Assert.True(jobs >= 0, "no jobs: section");

        var start = Array.IndexOf(Lines, $"  {job}:", jobs);
        Assert.True(start >= 0, $"no job {job}");

        foreach (var line in Lines.Skip(start + 1).TakeWhile(l => !JobHeader().IsMatch(l)))
        {
            var match = Regex.Match(line, $@"^    {Regex.Escape(key)}:\s*(.*)$");
            if (match.Success) return match.Groups[1].Value.Trim();
        }

        Assert.Fail($"job {job} has no {key}:");
        return "";
    }

    [GeneratedRegex(@"^  \S")]
    private static partial Regex JobHeader();
}
