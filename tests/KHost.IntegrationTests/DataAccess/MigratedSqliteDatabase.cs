using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;

namespace KHost.IntegrationTests.DataAccess;

/// <summary>A database file built by the migrations, as an install or an upgrade has it, opened with
/// no tracking as the app's own contexts are (<c>AddDataAccess</c>).</summary>
/// <remarks>Not <see cref="SqliteTestDatabase"/>'s <c>EnsureCreated</c>: that builds the schema from the
/// model, so a column the migrations never added would pass here and fail in the app.</remarks>
internal sealed class MigratedSqliteDatabase : IDbContextFactory<DefaultContext>, IDisposable
{
    private readonly string _path;
    private readonly DbContextOptions<DefaultContext> _options;

    public MigratedSqliteDatabase(string prefix)
    {
        _path = TempSqliteFile.NewPath(prefix);
        _options = new DbContextOptionsBuilder<DefaultContext>()
            .UseSqlite(TempSqliteFile.ConnectionString(_path))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        using var context = CreateDbContext();
        context.Database.Migrate();
    }

    public DefaultContext CreateDbContext() => new(_options);

    public void Dispose() => TempSqliteFile.Delete(_path);
}
