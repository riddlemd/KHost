using System.Text.RegularExpressions;
using KHost.UnitTests.Domain.Services.Visualisations;

namespace KHost.UnitTests.Conventions;

/// <summary>The release workflow runs once per release, on a runner nobody watches, so a failure it
/// swallows ships a release that is quietly missing something.</summary>
public partial class ReleaseWorkflowTests
{
    /// <summary>pwsh does not stop on a native command's exit code: an empty answer from a failed
    /// <c>gh</c> reads the same as a real empty answer ("no previous release"), so the step passes.</summary>
    [Fact]
    public void ANativeCommandsOutputReadIntoAVariable_IsCheckedOnTheNextLine()
    {
        var lines = File.ReadAllLines(Path.Combine(VisualiserPresetServiceTests.RepositoryRoot(),
            ".github", "workflows", "release.yml"));

        var missed = lines
            .Select((line, index) => (line, index))
            .Where(l => NativeOutputRead().IsMatch(l.line))
            .Where(l => l.index + 1 >= lines.Length || !lines[l.index + 1].Contains("$LASTEXITCODE", StringComparison.Ordinal))
            .Select(l => $"line {l.index + 1}: {l.line.Trim()}")
            .ToList();

        Assert.Empty(missed);
    }

    [GeneratedRegex(@"^\s*\$\w+\s*=\s*(gh|git|python|dotnet|vpk)\s")]
    private static partial Regex NativeOutputRead();
}
