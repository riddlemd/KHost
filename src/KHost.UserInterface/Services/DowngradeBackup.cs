using Microsoft.Data.Sqlite;

namespace KHost.UserInterface.Services;

/// <summary>Copies the database and settings before KHost goes back from a test build to an older stable release.</summary>
/// <remarks>The test build may have changed the database in ways the older release does not expect; these copies are
/// what a host falls back on. Named like every other backup in the data folder's <c>cache</c>, with the versions in
/// the name.</remarks>
internal static class DowngradeBackup
{
    private const string Database = "khost.db";
    private const string Settings = "settings.json";

    /// <summary>The files written, database first; only what exists is copied.</summary>
    internal static IReadOnlyList<string> Run(string cacheDirectory, string? fromVersion, string toVersion, DateTime at)
    {
        var suffix = $".bak-pre-downgrade-{fromVersion ?? "unknown"}-to-{toVersion}-{at:yyyyMMdd-HHmm}";
        var written = new List<string>();

        var database = Path.Combine(cacheDirectory, Database);
        if (File.Exists(database))
        {
            // SQLite's own backup, not a file copy: KHost still has the database open, possibly mid-write.
            var copy = database + suffix;
            using (var from = new SqliteConnection($"Data Source={database};Mode=ReadOnly;Pooling=False"))
            using (var to = new SqliteConnection($"Data Source={copy};Pooling=False"))
            {
                from.Open();
                to.Open();
                from.BackupDatabase(to);
            }

            written.Add(copy);
        }

        var settings = Path.Combine(cacheDirectory, Settings);
        if (File.Exists(settings))
        {
            var copy = settings + suffix;
            File.Copy(settings, copy, overwrite: true);
            written.Add(copy);
        }

        return written;
    }
}
