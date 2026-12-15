using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.DataAccess;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using KHost.UserInterface.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;

namespace KHost.UnitTests.DataAccess;

/// <summary>A name already taken is refused and said under the field: the host log keeps one plain line
/// of it, not EF's two errors with their stacks. Any other database failure still logs as an error.</summary>
/// <remarks>Through the host's own log levels (<see cref="HostConfigurationExtensions.HostLogPipeline"/>),
/// the app's context options and a real SQLite database, so the events are the ones EF writes, under
/// the categories it writes them.</remarks>
public class RefusedSaveLoggingTests : IDisposable
{
    private const string CommandCategory = "Microsoft.EntityFrameworkCore.Database.Command";
    private const string UpdateCategory = "Microsoft.EntityFrameworkCore.Update";

    private readonly Capture _log = new();
    private readonly SerilogLoggerFactory _factory;
    private readonly SqliteTestDatabase _database;
    private readonly VenuesRepository _venues;
    private readonly UsersRepository _users;

    public RefusedSaveLoggingTests()
    {
        var logger = new LoggerConfiguration()
            .HostLogPipeline(LogLevel.Information)
            .WriteTo.Sink(_log)
            .CreateLogger();
        _factory = new SerilogLoggerFactory(logger, dispose: true);
        _database = new SqliteTestDatabase(options => RefusedSaveLogging.Configure(options.UseLoggerFactory(_factory), _factory));
        _venues = new VenuesRepository(_database, _factory.CreateLogger<BaseRepository<Venue>>());
        _users = new UsersRepository(_database, _factory.CreateLogger<BaseRepository<KHostUser>>());
    }

    [Fact]
    public async Task ATakenName_LogsOneRefusedLine_AndNoError()
    {
        await _venues.CreateAsync(new Venue { Name = "The Alley" });
        _log.Events.Clear();

        await Assert.ThrowsAsync<KHostException>(() => _venues.CreateAsync(new Venue { Name = "The Alley" }));

        Assert.DoesNotContain(_log.Events, e => e.Level >= LogEventLevel.Warning);
        var refused = Assert.Single(_log.Events, e => e.Level == LogEventLevel.Information);
        Assert.Contains("There is already a venue called “The Alley”", refused.RenderMessage());
    }

    [Fact]
    public async Task ARenameOntoATakenName_LogsOneRefusedLine_AndNoError()
    {
        await _venues.CreateAsync(new Venue { Name = "The Alley" });
        var annex = await _venues.CreateAsync(new Venue { Name = "The Annex" });
        var renamed = (await _venues.ReadAsync(annex.Id))!;
        renamed.Name = "The Alley";
        _log.Events.Clear();

        await Assert.ThrowsAsync<KHostException>(() => _venues.UpdateAsync(renamed));

        Assert.DoesNotContain(_log.Events, e => e.Level >= LogEventLevel.Warning);
        Assert.Single(_log.Events, e => e.Level == LogEventLevel.Information);
    }

    [Fact]
    public async Task ARenameOntoATakenSingersName_LogsOneRefusedLine_AndNoError()
    {
        await _users.CreateAsync(new KHostUser { Name = "Ada" });
        var grace = await _users.CreateAsync(new KHostUser { Name = "Grace" });
        var renamed = (await _users.ReadAsync(grace.Id))!;
        renamed.Name = "Ada";
        _log.Events.Clear();

        await Assert.ThrowsAsync<KHostException>(() => _users.UpdateAsync(renamed));

        Assert.DoesNotContain(_log.Events, e => e.Level >= LogEventLevel.Warning);
        Assert.Single(_log.Events, e => e.Level == LogEventLevel.Information);
    }

    [Fact]
    public async Task AProviderIdAnotherSingerHolds_LogsOneRefusedLine_AndNoError()
    {
        var ada = await _users.CreateAsync(new KHostUser { Name = "Ada" });
        var grace = await _users.CreateAsync(new KHostUser { Name = "Grace" });
        await _users.AddForeignKeyAsync(ada.Id, "Example", "42", isEphemeral: false);
        _log.Events.Clear();

        await Assert.ThrowsAsync<KHostException>(() => _users.AddForeignKeyAsync(grace.Id, "Example", "42", isEphemeral: false));

        Assert.DoesNotContain(_log.Events, e => e.Level >= LogEventLevel.Warning);
        Assert.Single(_log.Events, e => e.Level == LogEventLevel.Information);
    }

    /// <summary>Only a save that turns the refusal into a message for the host is quiet about it.</summary>
    [Fact]
    public async Task ATakenNameOutsideARefusingSave_StillLogsEfsErrors()
    {
        await _venues.CreateAsync(new Venue { Name = "The Alley" });

        await using (var context = _database.CreateDbContext())
        {
            context.Add(new Venue { Name = "The Alley" });
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }

        Assert.Contains(_log.Events, e => e.Level == LogEventLevel.Error && Category(e) == CommandCategory);
        Assert.Contains(_log.Events, e => e.Level == LogEventLevel.Error && Category(e) == UpdateCategory && e.Exception is DbUpdateException);
    }

    /// <summary>SQLite reports every constraint as the same code; only a unique one is a refusal.</summary>
    [Fact]
    public async Task AForeignKeyFailure_StillLogsEfsErrors()
    {
        await Assert.ThrowsAsync<DbUpdateException>(() => _users.AddForeignKeyAsync(Guid.NewGuid(), "Example", "42", isEphemeral: false));

        Assert.Contains(_log.Events, e => e.Level == LogEventLevel.Error && Category(e) == CommandCategory);
        Assert.Contains(_log.Events, e => e.Level == LogEventLevel.Error && Category(e) == UpdateCategory && e.Exception is DbUpdateException);
    }

    [Fact]
    public async Task ANotNullFailure_StillLogsEfsErrors()
    {
        await using (var context = _database.CreateDbContext())
        {
            context.Add(new Venue { Name = null! });
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }

        Assert.Contains(_log.Events, e => e.Level == LogEventLevel.Error && Category(e) == CommandCategory);
        Assert.Contains(_log.Events, e => e.Level == LogEventLevel.Error && Category(e) == UpdateCategory && e.Exception is DbUpdateException);
    }

    /// <summary>The app's own contexts get the rule, not only these tests'.</summary>
    [Fact]
    public void TheAppsContexts_TakeEfsSaveErrorsOffTheLogger()
    {
        using var services = new ServiceCollection().AddLogging().AddDataAccess().BuildServiceProvider();

        var core = services.GetRequiredService<DbContextOptions<DefaultContext>>().FindExtension<CoreOptionsExtension>()!;

        Assert.Equal(LogLevel.Debug, core.WarningsConfiguration.GetLevel(RelationalEventId.CommandError));
        Assert.Equal(LogLevel.Debug, core.WarningsConfiguration.GetLevel(CoreEventId.SaveChangesFailed));
        Assert.NotNull(core.DbContextLogger);
    }

    private static string? Category(LogEvent e)
        => e.Properties.TryGetValue(Constants.SourceContextPropertyName, out var value) && value is ScalarValue { Value: string category }
            ? category
            : null;

    public void Dispose()
    {
        _database.Dispose();
        _factory.Dispose();
    }

    private sealed class Capture : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            lock (Events) Events.Add(logEvent);
        }
    }
}
