using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Telemetry;
using KHost.UserInterface.Services;
using Serilog;
using KHost.Common.Storage;

namespace KHost.UserInterface.Startup;

/// <summary>The configuration sources and the logging pipeline, both settled before anything else
/// touches <see cref="WebApplicationBuilder"/>.</summary>
internal static class HostConfigurationExtensions
{
    /// <summary>Adds the sources the rest of startup, and the app itself, read from.</summary>
    internal static void AddKHostConfiguration(this WebApplicationBuilder builder, bool headless)
    {
        // The window locks itself down (no reload, no back, no inspector); a browser tab does not.
        builder.Configuration.AddInMemoryCollection(
            [new KeyValuePair<string, string?>(Program.NativeShellKey, (!headless).ToString())]);

        // The App Settings page writes this overlay; registered last, it wins over the
        // deployment defaults, and reload-on-change lets IOptionsMonitor bindings apply live.
        builder.Configuration.AddJsonFile(
            Path.Combine(AppPaths.Cache, AppSettingsService.OverlayFileName),
            optional: true,
            reloadOnChange: true);
    }

    /// <summary>How long a graceful exit waits on what is still open before ending it anyway.</summary>
    /// <remarks>The host's default is 30 seconds, and the web server spends all of it waiting on a browser
    /// that keeps its connection open (a headless console tab did): the process, and its single-instance
    /// lock, outlive the exit, so starting KHost again in that time is refused as already running. Every
    /// shutdown step that matters runs before this wait, in the ApplicationStopping hooks.</remarks>
    internal static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Bounds a graceful exit by <see cref="ShutdownTimeout"/>.</summary>
    internal static void LimitShutdownWait(this IServiceCollection services)
        => services.Configure<HostOptions>(options => options.ShutdownTimeout = ShutdownTimeout);

    /// <summary>Wires Serilog, the log directory sweep, and log retention.</summary>
    internal static void AddKHostLogging(this WebApplicationBuilder builder)
    {
        var logDirectory = AppPaths.Logs;
        Directory.CreateDirectory(logDirectory);
        KHostLogFiles.SweepStaleLogs(logDirectory);

        var logFilePath = Path.Combine(logDirectory, KHostLogFiles.HostFileName());
        var logLevel = HostLogLevel.Read(builder.Configuration);

        builder.Host.UseSerilog((_, _, cfg) => cfg
            .HostLogPipeline(logLevel)
            .WriteTo.Console()
            .WriteTo.File(
                path: logFilePath,
                // Infinite: the filename already carries the launch timestamp, so a date-rolled
                // segment on top of it would just repeat today's date in the name.
                rollingInterval: RollingInterval.Infinite,
                rollOnFileSizeLimit: true,
                fileSizeLimitBytes: 10_000_000,
                retainedFileCountLimit: null,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}"));

        builder.Services.AddSingleton<ILiveLogService>(new LiveLogService(logFilePath));

        // A sweep at launch never fires again for a host left running for weeks.
        builder.Services.AddHostedService(_ => new LogRetentionHostedService(logDirectory));

        // A screen launched while the host is raised is raised with it, unless LocalScreen:LogLevel says otherwise.
        builder.Services.PostConfigure<LocalScreenProvider.ServiceOptions>(options => options.LogLevel ??= logLevel.ToString());
    }

    /// <summary>What reaches the host log, before the sinks: the levels for the host and for the framework.</summary>
    /// <remarks>Its own method so a test reads EF's save errors through the same levels (RefusedSaveLoggingTests).</remarks>
    internal static LoggerConfiguration HostLogPipeline(this LoggerConfiguration cfg, LogLevel logLevel)
    {
        var frameworkLogLevel = HostLogLevel.ToSerilog(HostLogLevel.ForFramework(logLevel));

        return cfg
            .MinimumLevel.Is(HostLogLevel.ToSerilog(logLevel))
            .MinimumLevel.Override("Microsoft", frameworkLogLevel)
            .MinimumLevel.Override("Microsoft.AspNetCore", frameworkLogLevel);
    }
}
