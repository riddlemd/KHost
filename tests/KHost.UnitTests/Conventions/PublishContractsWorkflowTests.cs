using System.Text.RegularExpressions;
using KHost.UnitTests.Domain.Services.Visualisations;

namespace KHost.UnitTests.Conventions;

/// <summary>A version pushed to nuget.org can never be replaced, and nothing on nuget.org's side
/// checks which branch the run came from, so the workflow alone decides what gets published.</summary>
public partial class PublishContractsWorkflowTests
{
    private static readonly string[] Lines = File.ReadAllLines(Path.Combine(
        VisualiserPresetServiceTests.RepositoryRoot(), ".github", "workflows", "publish-contracts.yml"));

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
