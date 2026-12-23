using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KHost.IntegrationTests.DataAccess.Migrations;

/// <summary>The Venue logo badge drew the placeholder image until it got a setting of its own: the
/// upgrade copies each venue's placeholder image, and each host's own, into the logo, so nothing on
/// screen changes. The downgrade takes both logo settings out again.</summary>
[Trait("Category", "Database")]
public class VenueLogosTests : IDisposable
{
    private const string BeforeLogos = "20261223214211_VenueMarqueeOncePerPass";
    private const string Logos = "20261223220834_VenueLogos";

    private readonly string _dbPath = TempSqliteFile.NewPath("khost-venue-logos");
    private readonly DbContextOptions<DefaultContext> _options;

    public VenueLogosTests()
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
    public async Task Upgrade_AVenueWithAPlaceholderImage_GetsItAsItsLogo()
    {
        await MigrateToAsync(BeforeLogos);
        var picture = Guid.NewGuid().ToString();
        var withImage = await InsertVenueAsync("Bar 21", $$"""{"BrandingImageMediaId":"{{picture}}","TippingEnabled":true}""");

        await MigrateToAsync(Logos);

        Assert.Equal(picture, await VenueSettingAsync(withImage, "VenueLogoMediaId"));
        Assert.Equal(picture, await VenueSettingAsync(withImage, "BrandingImageMediaId"));
        Assert.Null(await VenueSettingAsync(withImage, "HostLogoMediaId"));
        Assert.Equal("1", await VenueSettingAsync(withImage, "TippingEnabled"));
    }

    [Fact]
    public async Task Upgrade_AVenueWithNoPlaceholderImage_GetsNoLogo()
    {
        await MigrateToAsync(BeforeLogos);
        var noKey = await InsertVenueAsync("Dark Room", """{"TippingEnabled":true}""");
        var nullImage = await InsertVenueAsync("Blank Room", """{"BrandingImageMediaId":null}""");

        await MigrateToAsync(Logos);

        Assert.Null(await VenueSettingTypeAsync(noKey, "VenueLogoMediaId"));
        Assert.Null(await VenueSettingTypeAsync(nullImage, "VenueLogoMediaId"));
    }

    [Fact]
    public async Task Upgrade_AHostKeepingTheirOwnPlaceholderImage_GetsItAsTheirLogo()
    {
        await MigrateToAsync(BeforeLogos);
        var picture = Guid.NewGuid().ToString();
        var mike = await InsertHostAsync("Mike", $$"""{"BrandingImageMediaId":"{{picture}}","LyricsOffsetMilliseconds":-80}""");

        await MigrateToAsync(Logos);

        Assert.Equal(picture, await OverrideAsync(mike, "VenueLogoMediaId"));
        Assert.Equal(picture, await OverrideAsync(mike, "BrandingImageMediaId"));
        Assert.Equal("-80", await OverrideAsync(mike, "LyricsOffsetMilliseconds"));
        Assert.Null(await OverrideTypeAsync(mike, "HostLogoMediaId"));
    }

    /// <summary>A host's own "no picture" over a venue's took the logo away too, so it stays away.</summary>
    [Fact]
    public async Task Upgrade_AHostWhoseOwnPlaceholderImageIsNone_KeepsNoLogoOfTheirOwn()
    {
        await MigrateToAsync(BeforeLogos);
        var dee = await InsertHostAsync("Dee", """{"BrandingImageMediaId":null}""");

        await MigrateToAsync(Logos);

        Assert.Equal("null", await OverrideTypeAsync(dee, "VenueLogoMediaId"));
    }

    /// <summary>A host who never kept a placeholder image of their own follows the venue's logo.</summary>
    [Fact]
    public async Task Upgrade_AHostWithNoPlaceholderImageOfTheirOwn_KeepsNoLogoOfTheirOwn()
    {
        await MigrateToAsync(BeforeLogos);
        var sam = await InsertHostAsync("Sam", """{"LyricsOffsetMilliseconds":40}""");

        await MigrateToAsync(Logos);

        Assert.Null(await OverrideTypeAsync(sam, "VenueLogoMediaId"));
        Assert.Equal("40", await OverrideAsync(sam, "LyricsOffsetMilliseconds"));
    }

    [Fact]
    public async Task Downgrade_TakesBothLogosOut_AndKeepsThePlaceholderImage()
    {
        await MigrateToLatestAsync();
        var picture = Guid.NewGuid().ToString();
        var venue = await InsertVenueAsync("Bar 21",
            $$"""{"BrandingImageMediaId":"{{picture}}","VenueLogoMediaId":"{{Guid.NewGuid()}}","HostLogoMediaId":"{{Guid.NewGuid()}}"}""");
        var mike = await InsertHostAsync("Mike",
            $$"""{"BrandingImageMediaId":"{{picture}}","VenueLogoMediaId":null,"HostLogoMediaId":"{{Guid.NewGuid()}}"}""");

        await MigrateToAsync(BeforeLogos);

        Assert.Null(await VenueSettingTypeAsync(venue, "VenueLogoMediaId"));
        Assert.Null(await VenueSettingTypeAsync(venue, "HostLogoMediaId"));
        Assert.Equal(picture, await VenueSettingAsync(venue, "BrandingImageMediaId"));
        Assert.Null(await OverrideTypeAsync(mike, "VenueLogoMediaId"));
        Assert.Null(await OverrideTypeAsync(mike, "HostLogoMediaId"));
        Assert.Equal(picture, await OverrideAsync(mike, "BrandingImageMediaId"));
    }

    /// <summary>A venue as the app writes it, down and up again: read back by the app, its logo is
    /// its placeholder image and it has no host logo (the older build had none to keep).</summary>
    [Fact]
    public async Task DowngradeThenUpgrade_AVenueTheAppSaved_ReadsItsPlaceholderImageAsItsLogo()
    {
        await MigrateToLatestAsync();
        var picture = Guid.NewGuid();
        var venue = new Venue
        {
            Name = "Round Trip",
            Settings = new Venue.VenueSettings { BrandingImageMediaId = picture, HostLogoMediaId = Guid.NewGuid() },
        };
        await using (var context = new DefaultContext(_options))
        {
            context.Venues.Add(venue);
            await context.SaveChangesAsync();
        }

        await MigrateToAsync(BeforeLogos);
        await MigrateToLatestAsync();

        await using var read = new DefaultContext(_options);
        var settings = (await read.Venues.SingleAsync(v => v.Id == venue.Id)).Settings;
        Assert.Equal((picture, picture, (Guid?)null), (settings.BrandingImageMediaId!.Value, settings.VenueLogoMediaId, settings.HostLogoMediaId));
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

    /// <summary>A user with saved overrides, as a host keeps them.</summary>
    private async Task<string> InsertHostAsync(string name, string overrides)
    {
        var id = NewId();
        await InsertAsync("Users", new() { ["Id"] = $"'{id}'", ["Name"] = $"'{name}'", ["NameFolded"] = $"'{name.ToLowerInvariant()}'" });
        await InsertAsync("HostSettings", new() { ["UserId"] = $"'{id}'", ["Overrides"] = $"'{overrides}'" });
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

    private Task<string?> OverrideAsync(string user, string key)
        => ScalarAsync($"""SELECT json_extract("Overrides", '$.{key}') FROM "HostSettings" WHERE "UserId" = '{user}'""");

    private Task<string?> OverrideTypeAsync(string user, string key)
        => ScalarAsync($"""SELECT json_type("Overrides", '$.{key}') FROM "HostSettings" WHERE "UserId" = '{user}'""");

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
