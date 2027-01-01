using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KHost.IntegrationTests.DataAccess.Migrations;

/// <summary>The Preview panel ships on, but a venue saved before the setting existed has no key for it,
/// and a missing key reads as off: the upgrade writes it on into every venue, and the downgrade takes
/// it out again.</summary>
[Trait("Category", "Database")]
public class VenuePreviewPanelTests : IDisposable
{
    private const string BeforePreview = "20261231232658_VenueCdgBackground";
    private const string Preview = "20270101193505_VenuePreviewPanel";

    private readonly string _dbPath = TempSqliteFile.NewPath("khost-venue-preview");
    private readonly DbContextOptions<DefaultContext> _options;

    public VenuePreviewPanelTests()
        => _options = new DbContextOptionsBuilder<DefaultContext>()
            .UseSqlite(TempSqliteFile.ConnectionString(_dbPath))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

    public void Dispose()
    {
        TempSqliteFile.Delete(_dbPath);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Upgrade_AVenueSavedBeforeTheSetting_ReadsThePanelOn()
    {
        // Given a venue saved before the setting existed
        await MigrateToAsync(BeforePreview);
        var venue = await InsertVenueAsync("Bar 21", """{"TippingEnabled":true}""");

        // When the database is upgraded
        await MigrateToAsync(Preview);

        // Then the app reads the panel on, and the venue's other settings are kept
        await using var read = new DefaultContext(_options);
        var settings = (await read.Venues.SingleAsync(v => v.Name == "Bar 21")).Settings;
        Assert.True(settings.ShowPreviewPanel);
        Assert.Equal("1", await VenueSettingAsync(venue, "TippingEnabled"));
    }

    [Fact]
    public async Task Downgrade_TakesTheSettingOut()
    {
        // Given a venue with the panel turned off
        await MigrateToLatestAsync();
        var venue = await InsertVenueAsync("Dark Room", """{"ShowPreviewPanel":false,"TippingEnabled":true}""");

        // When the database is downgraded past the setting
        await MigrateToAsync(BeforePreview);

        // Then its key is gone and the rest stays
        Assert.Null(await VenueSettingTypeAsync(venue, "ShowPreviewPanel"));
        Assert.Equal("1", await VenueSettingAsync(venue, "TippingEnabled"));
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

    private async Task<string> InsertVenueAsync(string name, string settings)
    {
        var id = NewId();
        await InsertAsync("Venues", new()
        {
            ["Id"] = $"'{id}'",
            ["Name"] = $"'{name}'",
            ["NameFolded"] = $"'{name.ToLowerInvariant()}'",
            ["Settings"] = $"'{settings}'",
        });
        return id;
    }

    private static string NewId() => Guid.NewGuid().ToString().ToUpperInvariant();

    /// <summary>Writes a row as the schema of the moment stores it: the given columns, and a plain
    /// value for every other required column it has.</summary>
    private async Task InsertAsync(string table, Dictionary<string, string> given)
    {
        var columns = new Dictionary<string, string>(given);
        await using (var context = new DefaultContext(_options))
        {
            var connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // test-only table names, no user input
            command.CommandText = $"""PRAGMA table_info("{table}")""";
#pragma warning restore CA2100
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var (name, type, notNull, hasDefault) = (reader.GetString(1), reader.GetString(2), reader.GetInt32(3) == 1, !reader.IsDBNull(4));
                if (!notNull || hasDefault || columns.ContainsKey(name)) continue;

                columns[name] = type.Contains("INT", StringComparison.OrdinalIgnoreCase) || type.Contains("REAL", StringComparison.OrdinalIgnoreCase)
                    ? "0"
                    : name.Contains("Date", StringComparison.Ordinal) ? "'2026-12-01 20:00:00'" : "''";
            }
        }

        // A plain command, not ExecuteSqlRaw: the JSON's braces would read as format placeholders.
        await using var insert = new DefaultContext(_options);
        var link = insert.Database.GetDbConnection();
        await link.OpenAsync();
        await using var write = link.CreateCommand();
#pragma warning disable CA2100 // test-only literals, no user input
        write.CommandText =
            $"""INSERT INTO "{table}" ({string.Join(", ", columns.Keys.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Values)})""";
#pragma warning restore CA2100
        await write.ExecuteNonQueryAsync();
    }

    private Task<string?> VenueSettingAsync(string venue, string key)
        => ScalarAsync($"""SELECT json_extract("Settings", '$.{key}') FROM "Venues" WHERE "Id" = '{venue}'""");

    /// <summary>Null when the key is missing; "null" when it is there holding null.</summary>
    private Task<string?> VenueSettingTypeAsync(string venue, string key)
        => ScalarAsync($"""SELECT json_type("Settings", '$.{key}') FROM "Venues" WHERE "Id" = '{venue}'""");

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var context = new DefaultContext(_options);
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // fixed queries above, no user input
        command.CommandText = sql;
#pragma warning restore CA2100
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
