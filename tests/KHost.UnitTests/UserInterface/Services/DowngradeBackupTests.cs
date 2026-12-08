using KHost.UserInterface.Services;
using Microsoft.Data.Sqlite;

namespace KHost.UnitTests.UserInterface.Services;

// Going back to an older release from a test build may meet a database the test build changed, so the
// database and settings are copied first, named for the versions involved.
public sealed class DowngradeBackupTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "khost-downgrade-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime At = new(2026, 12, 8, 1, 30, 0);

    public DowngradeBackupTests() => Directory.CreateDirectory(_cache);

    [Fact]
    public void Run_CopiesTheDatabaseAndTheSettings()
    {
        using (var db = new SqliteConnection($"Data Source={Path.Combine(_cache, "khost.db")};Pooling=False"))
        {
            db.Open();
            using var create = db.CreateCommand();
            create.CommandText = "CREATE TABLE Singers (Name TEXT); INSERT INTO Singers VALUES ('Ann');";
            create.ExecuteNonQuery();
        }
        File.WriteAllText(Path.Combine(_cache, "settings.json"), """{ "Updates": { "Channel": "Stable" } }""");

        var written = DowngradeBackup.Run(_cache, "2.4.0-beta.1", "2.3.1", At);

        var stamp = "pre-downgrade-2.4.0-beta.1-to-2.3.1-20261208-0130";
        Assert.Equal(
            [Path.Combine(_cache, $"khost.db.bak-{stamp}"), Path.Combine(_cache, $"settings.json.bak-{stamp}")],
            written);
        Assert.Equal(File.ReadAllText(Path.Combine(_cache, "settings.json")), File.ReadAllText(written[1]));

        using var copy = new SqliteConnection($"Data Source={written[0]};Mode=ReadOnly;Pooling=False");
        copy.Open();
        using var read = copy.CreateCommand();
        read.CommandText = "SELECT Name FROM Singers";
        Assert.Equal("Ann", read.ExecuteScalar());
    }

    /// <summary>A copy that never saved settings, or has no database yet, backs up what it has.</summary>
    [Fact]
    public void Run_NothingThere_WritesNothing()
        => Assert.Empty(DowngradeBackup.Run(_cache, "2.4.0-beta.1", "2.3.1", At));

    /// <summary>The database is copied while KHost still has it open.</summary>
    [Fact]
    public void Run_TheDatabaseOpenElsewhere_StillCopiesIt()
    {
        using var open = new SqliteConnection($"Data Source={Path.Combine(_cache, "khost.db")};Pooling=False");
        open.Open();
        using (var create = open.CreateCommand())
        {
            create.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE Tips (Amount INTEGER); INSERT INTO Tips VALUES (5);";
            create.ExecuteNonQuery();
        }

        var written = DowngradeBackup.Run(_cache, "2.4.0-beta.2", "2.3.1", At);

        using var copy = new SqliteConnection($"Data Source={Assert.Single(written)};Mode=ReadOnly;Pooling=False");
        copy.Open();
        using var read = copy.CreateCommand();
        read.CommandText = "SELECT Amount FROM Tips";
        Assert.Equal(5L, read.ExecuteScalar());
    }

    public void Dispose()
    {
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }
}
