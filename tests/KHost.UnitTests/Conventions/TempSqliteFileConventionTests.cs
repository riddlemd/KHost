using System.Text.RegularExpressions;

namespace KHost.UnitTests.Conventions;

/// <summary>A test's database file is made, opened and deleted through <c>TempSqliteFile</c>.</summary>
/// <remarks>EF Core creates file databases in WAL mode. A path built by hand was deleted on its own,
/// and a pooled connection never closed the file, so every run left its <c>-wal</c> and
/// <c>-shm</c> files in the temp folder: 67,000 files and 38 GB in a week (issue #23).</remarks>
public partial class TempSqliteFileConventionTests
{
    /// <summary>The app's own database name. Tests of the data folder's layout (moving an old data
    /// folder, the downgrade backup, the deep clean) must use it, inside a folder they own.</summary>
    private const string AppDatabaseName = "khost";

    [Fact]
    public void TestSources_NeverBuildATempDatabasePathByHand()
    {
        Assert.Empty(Offenders(HandBuiltDatabasePaths));
    }

    [Fact]
    public void TestSources_OpenEveryFileDatabaseWithPoolingOff()
    {
        Assert.Empty(Offenders(PooledFileDatabases));
    }

    // The rule's own checks: each shape a leak has been written in, and the shapes that are fine.

    [Theory]
    [InlineData("var path = Path.Combine(Path.GetTempPath(), $\"khost-fts-{Guid.NewGuid():N}.db\");")]
    [InlineData("var path = Path.Combine(Path.GetTempPath(), \"khost-test.db\");")]
    [InlineData("var path = Path.Combine(\n    Path.GetTempPath(),\n    $\"khost-fts-{Guid.NewGuid():N}.db\");")]
    [InlineData("var path = Path.Combine(TestDataRoot.Folder, $\"khost-{Guid.NewGuid():N}.db\");")]
    [InlineData("var path = Path.Combine(_folder, \"library.sqlite\");")]
    [InlineData("var path = Path.ChangeExtension(Path.GetTempFileName(), \".db\");")]
    [InlineData("var path = Path.Combine(Path.GetTempPath(), \"khost.db\");")]
    public void HandBuiltDatabasePaths_FlagsEachShape(string source)
    {
        Assert.NotEmpty(HandBuiltDatabasePaths(source));
    }

    [Theory]
    [InlineData("var path = TempSqliteFile.NewPath(\"khost-fts\");")]
    [InlineData("Write(Path.Combine(legacy, \"cache\", \"khost.db\"), \"library\");")]
    [InlineData("string[] files = [\"cache/khost.db\", \"logs/khost.log\"];")]
    [InlineData("var json = Path.Combine(Path.GetTempPath(), \"khost-settings.json\");")]
    public void HandBuiltDatabasePaths_PassesTheHelperAndTheAppsOwnLayout(string source)
    {
        Assert.Empty(HandBuiltDatabasePaths(source));
    }

    [Theory]
    [InlineData("options.UseSqlite($\"Data Source={path}\");")]
    [InlineData("options.UseSqlite(\"DataSource=\" + path);")]
    [InlineData("var builder = new SqliteConnectionStringBuilder { DataSource = path };")]
    [InlineData("var builder = new SqliteConnectionStringBuilder\n{\n    DataSource = path,\n};")]
    [InlineData("options.UseSqlite(\"Filename=x.db\");")]
    [InlineData("options.UseSqlite($\"Mode=ReadWrite;Filename={path}\");")]
    [InlineData("var connection = new SqliteConnection(\n    $\"Data Source={path}\");\nvar other = \"Pooling=False\";")]
    public void PooledFileDatabases_FlagsEachShape(string source)
    {
        Assert.NotEmpty(PooledFileDatabases(source));
    }

    [Theory]
    [InlineData("options.UseSqlite(TempSqliteFile.ConnectionString(path));")]
    [InlineData("options.UseSqlite($\"Data Source={path};Pooling=False\");")]
    [InlineData("var connection = new SqliteConnection(\n    $\"Data Source={path};\" +\n    \"Pooling=False\");")]
    [InlineData("var builder = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };")]
    [InlineData("var connection = new SqliteConnection(\"DataSource=:memory:\");")]
    [InlineData("var connection = new SqliteConnection(\"Data Source=shared;Mode=Memory;Cache=Shared\");")]
    [InlineData("var row = new { FileName = $\"KHost.App-{version}-full.nupkg\" };")]
    public void PooledFileDatabases_PassesPoolingOffAndInMemory(string source)
    {
        Assert.Empty(PooledFileDatabases(source));
    }

    /// <summary>Every test project's sources and the helpers they share: the database tests live in
    /// KHost.IntegrationTests, so a scan of the unit tests alone would see none of them.</summary>
    private static List<string> Offenders(Func<string, IEnumerable<int>> rule)
    {
        var testsRoot = Path.Combine(RepositoryRoot(), "tests");
        var sources = Directory.EnumerateFiles(testsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();

        foreach (var project in new[] { "KHost.UnitTests", "KHost.IntegrationTests", "Shared" })
            Assert.Contains(sources, path => Path.GetRelativePath(testsRoot, path).StartsWith(project + Path.DirectorySeparatorChar, StringComparison.Ordinal));

        return sources
            .Where(path => !path.EndsWith($"{Path.DirectorySeparatorChar}TempSqliteFileConventionTests.cs"))
            // The helper itself, and its own tests (which check the path it makes ends in .db).
            .Where(path => !path.EndsWith($"{Path.DirectorySeparatorChar}TempSqliteFile.cs"))
            .Where(path => !path.EndsWith($"{Path.DirectorySeparatorChar}TempSqliteFileTests.cs"))
            .SelectMany(path => rule(File.ReadAllText(path))
                .Select(line => $"{Path.GetRelativePath(testsRoot, path)}:{line}"))
            .ToList();
    }

    /// <summary>Lines naming a database file by hand: any <c>.db</c>, <c>.db3</c>, <c>.sqlite</c> or
    /// <c>.sqlite3</c> string literal (use <c>TempSqliteFile.NewPath</c>), except the app's own
    /// <c>khost.db</c>, which is flagged too when its statement puts it straight in the temp folder.</summary>
    internal static IEnumerable<int> HandBuiltDatabasePaths(string source)
    {
        var lines = new SortedSet<int>();

        foreach (var (statement, start) in Statements(source))
        {
            var namesTheTempFolder = TempFolder().IsMatch(statement);

            foreach (Match literal in DatabaseFileLiteral().Matches(statement))
            {
                var appsOwn = literal.Groups["name"].Value.Equals(AppDatabaseName, StringComparison.OrdinalIgnoreCase);
                if (!appsOwn || namesTheTempFolder)
                    lines.Add(LineOf(source, start + literal.Index));
            }
        }

        return lines;
    }

    /// <summary>Lines opening a file database without pooling off: a statement naming a data source
    /// (<c>Data Source=</c>, <c>DataSource=</c>, a builder's <c>DataSource = …</c>, or <c>Filename=</c>
    /// in a connection string) with no <c>Pooling=False</c> in the same statement. In-memory
    /// databases leave no file, so they are fine.</summary>
    internal static IEnumerable<int> PooledFileDatabases(string source)
    {
        var lines = new SortedSet<int>();

        foreach (var (statement, start) in Statements(source))
        {
            if (PoolingOff().IsMatch(statement) || InMemory().IsMatch(statement))
                continue;

            foreach (Match dataSource in FileDataSource().Matches(statement))
                lines.Add(LineOf(source, start + dataSource.Index));
        }

        return lines;
    }

    /// <summary>The source cut after each semicolon that ends a line, so a statement split over
    /// several lines is read whole, while the semicolons inside a connection string never cut it.</summary>
    private static IEnumerable<(string Text, int Start)> Statements(string source)
    {
        var start = 0;

        foreach (Match end in StatementEnd().Matches(source))
        {
            yield return (source[start..(end.Index + 1)], start);
            start = end.Index + end.Length;
        }

        if (start < source.Length)
            yield return (source[start..], start);
    }

    private static int LineOf(string source, int index) => source.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex(@";[ \t]*(?://[^\n]*)?\r?\n")]
    private static partial Regex StatementEnd();

    /// <summary>The end of a string literal naming a database file; <c>name</c> is the part of the
    /// file name written right before the extension (empty after an interpolation hole).</summary>
    [GeneratedRegex(@"(?<name>[\w.\-]*)\.(?:db3?|sqlite3?)""", RegexOptions.IgnoreCase)]
    private static partial Regex DatabaseFileLiteral();

    [GeneratedRegex(@"\bGetTemp(?:Path|FileName)\s*\(\s*\)")]
    private static partial Regex TempFolder();

    [GeneratedRegex(@"\bData\s?Source\s*=|(?<=[""';])\s*Filename\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex FileDataSource();

    [GeneratedRegex(@"\bPooling\s*=\s*false\b", RegexOptions.IgnoreCase)]
    private static partial Regex PoolingOff();

    [GeneratedRegex(@":memory:|\bMode\s*=\s*Memory\b", RegexOptions.IgnoreCase)]
    private static partial Regex InMemory();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }
}
