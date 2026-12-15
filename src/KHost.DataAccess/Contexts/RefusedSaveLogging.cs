using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Contexts;

/// <summary>A name already taken is refused and said under the field, so the host log keeps one plain
/// line of it (the repository's) rather than EF's two errors; every other failed save still logs as an
/// error under EF's own categories.</summary>
/// <remarks>EF's "Failed executing DbCommand" entry carries no exception, so nothing downstream of the
/// logger (a Serilog filter) can tell a unique refusal from any other failure. Here EF hands over the
/// exception with the event: both events are taken off the logger and written again by
/// <see cref="Relog"/>, which leaves out only a unique violation inside <see cref="Refusing"/>, where
/// the repository turns it into a message for the host (or logs it as an error itself).</remarks>
internal static class RefusedSaveLogging
{
    /// <summary>SQLITE_CONSTRAINT_UNIQUE. SQLITE_CONSTRAINT alone (19) is every constraint: a foreign
    /// key or a NOT NULL as well.</summary>
    private const int SqliteUniqueViolation = 2067;

    private static readonly AsyncLocal<bool> _refusing = new();

    /// <summary>Marks the save made until disposal as one whose unique-index refusal the caller turns
    /// into a message for the host.</summary>
    internal static IDisposable Refusing()
    {
        var before = _refusing.Value;
        _refusing.Value = true;
        return new Restore(before);
    }

    /// <summary>Applies the rule to <paramref name="options"/>, writing the events it keeps through
    /// <paramref name="loggers"/>.</summary>
    internal static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, ILoggerFactory loggers)
    {
        var command = loggers.CreateLogger(DbLoggerCategory.Database.Command.Name);
        var update = loggers.CreateLogger(DbLoggerCategory.Update.Name);

        return options
            // Below the framework's Warning floor, so the host log never shows EF's own copy.
            .ConfigureWarnings(w => w.Log((RelationalEventId.CommandError, LogLevel.Debug), (CoreEventId.SaveChangesFailed, LogLevel.Debug)))
            .LogTo((id, _) => id == RelationalEventId.CommandError || id == CoreEventId.SaveChangesFailed,
                data => Relog(data, data.EventId == RelationalEventId.CommandError ? command : update));
    }

    /// <summary>Writes the event as EF would have, at Error, unless it is a refusal being handled.</summary>
    private static void Relog(EventData data, ILogger logger)
    {
        var exception = data switch
        {
            CommandErrorEventData failed => failed.Exception,
            DbContextErrorEventData failed => failed.Exception,
            _ => null,
        };

        if (_refusing.Value && IsUniqueViolation(exception))
            return;

        // EF's command entry names the SQL, not the exception; the save entry carries it.
        logger.Log(LogLevel.Error, data.EventId, data is DbContextErrorEventData ? exception : null, "{Message}", data.ToString());
    }

    private static bool IsUniqueViolation(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqliteException { SqliteExtendedErrorCode: SqliteUniqueViolation })
                return true;
        }

        return false;
    }

    private sealed class Restore(bool before) : IDisposable
    {
        public void Dispose() => _refusing.Value = before;
    }
}
