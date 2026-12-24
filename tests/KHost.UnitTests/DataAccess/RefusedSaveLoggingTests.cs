using KHost.DataAccess;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.DataAccess;

/// <summary>The app's context options take EF's save errors off the logger; what a refused save then
/// logs, against a real database, is in KHost.IntegrationTests (Category=Database).</summary>
public class RefusedSaveLoggingTests
{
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
}
