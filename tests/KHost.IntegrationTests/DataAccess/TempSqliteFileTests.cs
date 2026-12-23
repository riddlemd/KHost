using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;

namespace KHost.IntegrationTests.DataAccess;

/// <summary>A test's throwaway database file goes, and so does everything SQLite wrote beside it.</summary>
[Trait("Category", "Database")]
public class TempSqliteFileTests
{
    [Fact]
    public void Delete_AfterADatabaseWasMigratedAndWritten_LeavesNoFileOfItsName()
    {
        var path = TempSqliteFile.NewPath("khost-tempdb");

        using (var context = new DefaultContext(Options(path)))
        {
            context.Database.Migrate();
            context.Database.ExecuteSqlRaw("CREATE TABLE Probe (Value INTEGER); INSERT INTO Probe VALUES (1);");
        }

        TempSqliteFile.Delete(path);

        Assert.Empty(FilesNamedAfter(path));
    }

    /// <summary>With pooling on, the connection outlives the context and SQLite never tidies its
    /// side files; with it off, the last close checkpoints the log and removes them.</summary>
    [Fact]
    public void ConnectionString_ClosesTheFileWithItsContext_SoSqliteRemovesItsSideFiles()
    {
        var path = TempSqliteFile.NewPath("khost-tempdb");
        try
        {
            using (var context = new DefaultContext(Options(path)))
            {
                context.Database.Migrate();
                context.Database.ExecuteSqlRaw("CREATE TABLE Probe (Value INTEGER); INSERT INTO Probe VALUES (1);");
            }

            Assert.Equal([path], FilesNamedAfter(path));
        }
        finally
        {
            TempSqliteFile.Delete(path);
        }
    }

    private static DbContextOptions<DefaultContext> Options(string path) =>
        new DbContextOptionsBuilder<DefaultContext>().UseSqlite(TempSqliteFile.ConnectionString(path)).Options;

    private static string[] FilesNamedAfter(string path) =>
        Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*");
}
