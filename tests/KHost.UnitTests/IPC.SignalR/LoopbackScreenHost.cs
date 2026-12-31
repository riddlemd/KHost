using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using KHost.IPC.SignalR;
using KHost.IPC.SignalR.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.IPC.SignalR;

/// <summary>A real screen hub on a fixed loopback port that can go down and come back, so a client's
/// retry loops meet a host that is genuinely unreachable and then genuinely answers again.</summary>
internal sealed class LoopbackScreenHost : IAsyncDisposable
{
    private readonly Dictionary<string, byte[]> _keys = [];
    private WebApplication? _app;

    public LoopbackScreenHost()
    {
        // Port 0 would give a different port on each start; a client retries the one URL it was given.
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
    }

    public int Port { get; }

    public string Url => $"http://127.0.0.1:{Port}/ipc/screen";

    public ScreenServerService Server => _app?.Services.GetRequiredService<ScreenServerService>()
        ?? throw new InvalidOperationException("The host is not running.");

    /// <summary>Sent to a screen just ahead of its register being handled while
    /// <see cref="StallBeforeRegistering"/> is set.</summary>
    public const string StallMethod = "Stall";

    /// <summary>A screen that holds its handler for <see cref="StallMethod"/> keeps everything the hub
    /// sends after it, the refusal reason included, queued until it lets go.</summary>
    public volatile bool StallBeforeRegistering;

    /// <summary>How long a stop waits for open connections to drain. Zero keeps the outage tests fast;
    /// a test about the drain itself sets the framework's real default.</summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.Zero;

    /// <summary>Awaited while the host stops, after SignalR has closed its links and before Kestrel
    /// stops listening: the window in which KHost runs its own shutdown work.</summary>
    public Func<CancellationToken, Task>? BeforeServerStops { get; set; }

    private int _connectionsSeen;

    /// <summary>Hub connections whose OnConnectedAsync has finished, accepted or not.</summary>
    public int ConnectionsSeen => Volatile.Read(ref _connectionsSeen);

    public byte[] Provision(string screenId) => _keys[screenId] = RandomNumberGenerator.GetBytes(32);

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = ShutdownTimeout);
        builder.Services.AddSignalR(o => o.AddFilter(new StallFilter(this))).AddJsonProtocol(o =>
            o.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, ScreenCommandJsonContext.Default));
        builder.Services.AddOptions<ScreenServerService.ServiceOptions>();
        builder.Services.AddSingleton<IScreenKeyStore>(new KeyStore(_keys));
        builder.Services.AddSingleton<ScreenServerService>();
        builder.Services.AddSingleton<IScreenServer>(sp => sp.GetRequiredService<ScreenServerService>());
        builder.Services.AddSingleton<IHubCallback>(sp => sp.GetRequiredService<ScreenServerService>());

        _app = builder.Build();
        // Registered before SignalR's connection manager exists, and stopping callbacks run last-in first-out,
        // so this runs after SignalR has closed its links and before Kestrel stops listening.
        _app.Lifetime.ApplicationStopping.Register(() =>
            BeforeServerStops?.Invoke(CancellationToken.None).GetAwaiter().GetResult());
        _app.MapHub<ScreenHub>("/ipc/screen");
        await _app.StartAsync();
    }

    public async Task StopAsync()
    {
        if (_app is null) return;

        await _app.StopAsync();
        await _app.DisposeAsync();
        _app = null;
    }

    public async Task<string?> RegisteredScreenIdAsync()
    {
        await foreach (var screen in Server.GetConnectedScreensAsync())
            return screen.ScreenId;

        return null;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private sealed class StallFilter(LoopbackScreenHost host) : IHubFilter
    {
        public async ValueTask<object?> InvokeMethodAsync(
            HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
        {
            if (host.StallBeforeRegistering && invocationContext.HubMethodName == nameof(ScreenHub.RegisterScreenAsync))
                await invocationContext.Hub.Clients.Caller.SendAsync(StallMethod);

            return await next(invocationContext);
        }

        public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
        {
            await next(context);
            Interlocked.Increment(ref host._connectionsSeen);
        }
    }

    private sealed class KeyStore(Dictionary<string, byte[]> keys) : IScreenKeyStore
    {
        public Task<string> ProvisionAsync(string screenId, CancellationToken cancellationToken = default)
        {
            keys[screenId] = RandomNumberGenerator.GetBytes(32);
            return Task.FromResult($"/keys/{screenId}.key");
        }

        public byte[]? GetKey(string screenId) => keys.GetValueOrDefault(screenId);

        public void Revoke(string screenId) => keys.Remove(screenId);
    }
}

/// <summary>Every line logged through it, from any category.</summary>
internal sealed class RecordingLog : ILoggerFactory, ILogger
{
    private readonly Lock _lock = new();
    private readonly List<(LogLevel Level, string Message, Exception? Exception)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries
    {
        get { lock (_lock) { return [.. _entries]; } }
    }

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Containing(string text)
        => [.. Entries.Where(e => e.Message.Contains(text, StringComparison.Ordinal))];

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_lock) { _entries.Add((logLevel, formatter(state, exception), exception)); }
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider) { }

    public void Dispose() { }
}
