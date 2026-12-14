namespace KHost.UnitTests.DataAccess;

/// <summary>A test's throwaway SQLite database file in the temp folder: its path, how to open it,
/// and how to remove it with everything SQLite writes beside it.</summary>
/// <remarks>EF Core creates a file database in WAL mode, so SQLite keeps <c>-wal</c> and <c>-shm</c>
/// files next to it until its last connection closes. A pooled connection outlives the test and
/// never closes, and deleting only the <c>.db</c> then left both behind on every run (issue #23).
/// Open the file with <see cref="ConnectionString"/> (pooling off: never clear the pools instead,
/// see <c>NoSqlitePoolClearingTests</c>) and remove it with <see cref="Delete"/>.</remarks>
internal static class TempSqliteFile
{
    private static readonly string[] Suffixes = ["", "-wal", "-shm", "-journal"];

    /// <summary>A new, unused path such as <c>&lt;temp&gt;/khost-fts-&lt;guid&gt;.db</c>.</summary>
    public static string NewPath(string prefix) => Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}.db");

    public static string ConnectionString(string path) => $"Data Source={path};Pooling=False";

    /// <summary>Removes the database and its side files; one still held open is left, never thrown.</summary>
    public static void Delete(string path)
    {
        foreach (var suffix in Suffixes)
        {
            try { File.Delete(path + suffix); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
