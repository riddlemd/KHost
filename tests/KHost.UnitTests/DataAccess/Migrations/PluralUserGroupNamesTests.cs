using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KHost.UnitTests.DataAccess.Migrations;

/// <summary>The built-in groups take plural names (Admins, Regulars, like Hosts), but only where the
/// install still has the name it was given: a host's own rename, or a group of theirs already holding
/// the plural, is left alone and never fails the upgrade.</summary>
public class PluralUserGroupNamesTests : IDisposable
{
    private const string BeforeRename = "20261211203250_AddHosts";
    private const string AdminId = "00000000-0000-0000-0000-000000000001";
    private const string RegularId = "00000000-0000-0000-0000-000000000002";
    private const string HostsId = "00000000-0000-0000-0000-000000000003";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"khost-plural-groups-{Guid.NewGuid():N}.db");
    private readonly DbContextOptions<DefaultContext> _options;

    public PluralUserGroupNamesTests()
        => _options = new DbContextOptionsBuilder<DefaultContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;

    public void Dispose()
    {
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task NewInstall_HasPluralNames()
    {
        await using (var context = new DefaultContext(_options))
            await context.Database.MigrateAsync();

        var names = await NamesAsync();
        Assert.Equal("Admins", names[AdminId]);
        Assert.Equal("Regulars", names[RegularId]);
        Assert.Equal("Hosts", names[HostsId]);
    }

    [Fact]
    public async Task Upgrade_UntouchedNames_BecomePlural_WithTheirFoldedNames()
    {
        await MigrateToAsync(BeforeRename);

        await MigrateToLatestAsync();

        Assert.Equal("Admins", (await NamesAsync())[AdminId]);
        Assert.Equal("Regulars", (await NamesAsync())[RegularId]);
        Assert.Equal("admins", (await FoldedAsync())[AdminId]);
        Assert.Equal("regulars", (await FoldedAsync())[RegularId]);
    }

    [Fact]
    public async Task Upgrade_ABuiltInTheHostRenamed_KeepsTheirName()
    {
        await MigrateToAsync(BeforeRename);
        await SqlAsync($"""UPDATE "UserGroups" SET "Name" = 'VIPs', "NameFolded" = 'vips' WHERE "Id" = '{RegularId}'""");

        await MigrateToLatestAsync();

        var names = await NamesAsync();
        Assert.Equal("VIPs", names[RegularId]);
        Assert.Equal("Admins", names[AdminId]);
    }

    [Fact]
    public async Task Upgrade_TheirOwnGroupAlreadyCalledAdmins_LeavesBothAsTheyWere()
    {
        await MigrateToAsync(BeforeRename);
        var theirs = Guid.NewGuid().ToString().ToUpperInvariant();
        await SqlAsync($"""INSERT INTO "UserGroups" ("Id", "Name", "NameFolded", "Description", "ExcludeFromSingerQueue") VALUES ('{theirs}', 'Admins', 'admins', '', 0)""");

        await MigrateToLatestAsync();

        var names = await NamesAsync();
        Assert.Equal("Admin", names[AdminId]);
        Assert.Equal("Admins", names[theirs]);
        Assert.Equal("Regulars", names[RegularId]);
    }

    [Fact]
    public async Task Upgrade_TheirOwnGroupDifferingOnlyInCase_StillCountsAsTaken()
    {
        await MigrateToAsync(BeforeRename);
        var theirs = Guid.NewGuid().ToString().ToUpperInvariant();
        await SqlAsync($"""INSERT INTO "UserGroups" ("Id", "Name", "NameFolded", "Description", "ExcludeFromSingerQueue") VALUES ('{theirs}', 'regulars', 'regulars', '', 0)""");

        await MigrateToLatestAsync();

        var names = await NamesAsync();
        Assert.Equal("Regular", names[RegularId]);
        Assert.Equal("regulars", names[theirs]);
    }

    [Fact]
    public async Task Downgrade_PutsTheSingularNamesBack_OnlyWhereStillPlural()
    {
        await MigrateToLatestAsync();
        await SqlAsync($"""UPDATE "UserGroups" SET "Name" = 'Staff', "NameFolded" = 'staff' WHERE "Id" = '{AdminId}'""");

        await MigrateToAsync(BeforeRename);

        var names = await NamesAsync();
        Assert.Equal("Staff", names[AdminId]);
        Assert.Equal("Regular", names[RegularId]);
    }

    private async Task MigrateToAsync(string migration)
    {
        await using var context = new DefaultContext(_options);
        await context.GetService<IMigrator>().MigrateAsync(migration);
    }

    private async Task MigrateToLatestAsync()
    {
        await using var context = new DefaultContext(_options);
        await context.Database.MigrateAsync();
    }

    private async Task SqlAsync(string sql)
    {
        await using var context = new DefaultContext(_options);
#pragma warning disable EF1002 // test-only literals, no user input
        await context.Database.ExecuteSqlRawAsync(sql);
#pragma warning restore EF1002
    }

    private Task<Dictionary<string, string>> NamesAsync() => ColumnAsync("""SELECT "Id", "Name" FROM "UserGroups" """);

    private Task<Dictionary<string, string>> FoldedAsync() => ColumnAsync("""SELECT "Id", "NameFolded" FROM "UserGroups" """);

    private async Task<Dictionary<string, string>> ColumnAsync(string query)
    {
        await using var context = new DefaultContext(_options);
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // fixed queries above, no user input
        command.CommandText = query;
#pragma warning restore CA2100
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }
}
