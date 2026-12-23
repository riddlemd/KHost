using System.Text.RegularExpressions;

namespace KHost.UnitTests.Conventions;

/// <summary>A test's database file is made, opened and deleted through <c>TempSqliteFile</c>.</summary>
/// <remarks>EF Core creates file databases in WAL mode. A path built by hand was deleted on its own,
/// and a pooled connection never closed the file, so every run left its <c>-wal</c> and
/// <c>-shm</c> files in the temp folder: 67,000 files and 38 GB in a week (issue #23).</remarks>
public partial class TempSqliteFileConventionTests
{
    [Fact]
    public void TestSources_NeverBuildATempDatabasePathByHand()
    {
        Assert.Empty(Offenders(HandBuiltDatabasePath()));
    }

    [Fact]
    public void TestSources_OpenEveryFileDatabaseWithPoolingOff()
    {
        Assert.Empty(Offenders(PooledFileConnectionString()));
    }

    /// <summary>Every test project's sources and the helpers they share: the database tests live in
    /// KHost.IntegrationTests, so a scan of the unit tests alone would see none of them.</summary>
    private static List<string> Offenders(Regex pattern)
    {
        var testsRoot = Path.Combine(RepositoryRoot(), "tests");
        var sources = Directory.EnumerateFiles(testsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();

        foreach (var project in new[] { "KHost.UnitTests", "KHost.IntegrationTests", "Shared" })
            Assert.Contains(sources, path => Path.GetRelativePath(testsRoot, path).StartsWith(project + Path.DirectorySeparatorChar, StringComparison.Ordinal));

        return sources
            .Where(path => !path.EndsWith($"{Path.DirectorySeparatorChar}TempSqliteFileConventionTests.cs"))
            .Where(path => !path.EndsWith($"{Path.DirectorySeparatorChar}TempSqliteFile.cs"))
            .SelectMany(path => File.ReadLines(path)
                .Select((line, index) => (line, index))
                .Where(entry => pattern.IsMatch(entry.line))
                .Select(entry => $"{Path.GetRelativePath(testsRoot, path)}:{entry.index + 1}"))
            .ToList();
    }

    /// <summary><c>Path.Combine(Path.GetTempPath(), $"khost-…{Guid…}.db")</c>: use <c>TempSqliteFile.NewPath</c>.</summary>
    [GeneratedRegex(@"GetTempPath\(\)\s*,\s*\$""[^""]*\.db""")]
    private static partial Regex HandBuiltDatabasePath();

    /// <summary>A line naming a file data source without <c>Pooling=False</c> (in-memory databases are fine).</summary>
    [GeneratedRegex(@"^(?!.*Pooling=False).*Data ?Source=(?!:memory:)", RegexOptions.IgnoreCase)]
    private static partial Regex PooledFileConnectionString();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }
}
