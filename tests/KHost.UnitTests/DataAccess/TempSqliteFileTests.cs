namespace KHost.UnitTests.DataAccess;

/// <summary>A test's throwaway database file goes, and so does everything SQLite wrote beside it.</summary>
/// <remarks>The cases that migrate a real database file are in KHost.IntegrationTests (Category=Database).</remarks>
public class TempSqliteFileTests
{
    [Fact]
    public void Delete_RemovesSideFilesLeftByACrashedRun()
    {
        var path = TempSqliteFile.NewPath("khost-tempdb");
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            File.WriteAllBytes(path + suffix, [0]);

        TempSqliteFile.Delete(path);

        Assert.Empty(FilesNamedAfter(path));
    }

    [Fact]
    public void NewPath_IsInTheTempFolderAndNewEachTime()
    {
        var first = TempSqliteFile.NewPath("khost-tempdb");
        var second = TempSqliteFile.NewPath("khost-tempdb");

        Assert.Equal(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(first));
        Assert.StartsWith("khost-tempdb-", Path.GetFileName(first));
        Assert.EndsWith(".db", first);
        Assert.NotEqual(first, second);
    }

    private static string[] FilesNamedAfter(string path) =>
        Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*");
}
