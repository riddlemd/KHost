using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.DataAccess.Repositories;

/// <summary>Against a database built by the migrations, so the Hosts group and the host table are
/// exactly what an upgrade gets.</summary>
public class HostSettingsRepositoryTests : IDisposable
{
    private static readonly Guid HostsGroupId = new("00000000-0000-0000-0000-000000000003");

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"khost-hosts-{Guid.NewGuid():N}.db");
    private readonly List<string> _extraPaths = [];
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly HostSettingsRepository _repository;

    public HostSettingsRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite($"Data Source={_dbPath};Pooling=False")
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        _factory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<DefaultContext>>();

        using var context = _factory.CreateDbContext();
        context.Database.Migrate();

        _repository = new HostSettingsRepository(_factory, NullLogger<HostSettingsRepository>.Instance);
    }

    public void Dispose()
    {
        foreach (var path in _extraPaths.Append(_dbPath))
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Migrate_SeedsTheHostsGroup_WhoseMembersStillSing()
    {
        using var context = _factory.CreateDbContext();

        var group = await context.UserGroups.SingleAsync(g => g.Id == HostsGroupId);

        Assert.Equal("Hosts", group.Name);
        Assert.False(group.ExcludeFromSingerQueue);
    }

    /// <summary>Group names are unique, so a group the host already called "Hosts" must not fail the
    /// upgrade or lose its members.</summary>
    [Fact]
    public async Task Migrate_AGroupAlreadyCalledHosts_KeepsItUnderAnotherName()
    {
        var path = Path.Combine(Path.GetTempPath(), $"khost-hosts-upgrade-{Guid.NewGuid():N}.db");
        _extraPaths.Add(path);
        var options = new DbContextOptionsBuilder<DefaultContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        var theirs = Guid.NewGuid();

        await using (var before = new DefaultContext(options))
        {
            await before.GetService<IMigrator>().MigrateAsync("20261211191547_VenueSingerBreakCrossfade");
            await before.Database.ExecuteSqlRawAsync(
                """INSERT INTO "UserGroups" ("Id", "Name", "NameFolded", "Description", "ExcludeFromSingerQueue") VALUES ({0}, 'Hosts', 'hosts', '', 0)""",
                theirs.ToString().ToUpperInvariant());
        }

        await using var after = new DefaultContext(options);
        await after.Database.MigrateAsync();

        var groups = await after.UserGroups.AsNoTracking().ToListAsync();
        Assert.Equal("Hosts", groups.Single(g => g.Id == HostsGroupId).Name);
        Assert.Equal("Hosts (yours)", groups.Single(g => g.Id == theirs).Name);
    }

    [Fact]
    public async Task ReadOverrides_NeverSaved_IsNull()
        => Assert.Null(await _repository.ReadOverridesAsync(Guid.NewGuid()));

    [Fact]
    public async Task SaveOverrides_ThenRead_ReturnsTheLatest()
    {
        var host = await SeedUserAsync("Mike");

        await _repository.SaveOverridesAsync(host, """{"LyricsOffsetMilliseconds":-80}""");
        await _repository.SaveOverridesAsync(host, """{"TippingEnabled":false}""");

        Assert.Equal("""{"TippingEnabled":false}""", await _repository.ReadOverridesAsync(host));
    }

    [Fact]
    public async Task DeletingTheHost_DeletesTheirSettings()
    {
        var host = await SeedUserAsync("Mike");
        await _repository.SaveOverridesAsync(host, """{"TippingEnabled":false}""");

        var users = new UsersRepository(_factory, NullLogger<BaseRepository<KHostUser>>.Instance);
        Assert.True(await users.DeleteAsync(host));

        Assert.Null(await _repository.ReadOverridesAsync(host));
    }

    private async Task<Guid> SeedUserAsync(string name)
    {
        var users = new UsersRepository(_factory, NullLogger<BaseRepository<KHostUser>>.Instance);
        return (await users.CreateAsync(new KHostUser { Name = name })).Id;
    }
}
