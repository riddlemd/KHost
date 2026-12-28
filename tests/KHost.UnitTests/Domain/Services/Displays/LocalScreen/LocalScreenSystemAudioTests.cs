using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>The App Setting "Idle visualization follows this computer's sound" reaches the screen on
/// every connect and as soon as it is saved; the screen alone knows whether it can listen.</summary>
public sealed class LocalScreenSystemAudioTests : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(50);

    private readonly IScreenServer _screenServer = Substitute.For<IScreenServer>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly TestOptionsMonitor<LocalScreenProvider.ServiceOptions> _options = new(new() { FollowComputerSound = true });
    private LocalScreenDisplayProvider? _provider;

    public LocalScreenSystemAudioTests()
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = new() });
        _playback.CurrentProgram.Returns(new PlaybackProgram.Idle());
    }

    public void Dispose() => _provider?.Dispose();

    private LocalScreenDisplayProvider Provider(IOptionsMonitor<LocalScreenProvider.ServiceOptions>? options)
    {
        var services = new ServiceCollection().AddSingleton(_playback);
        if (options is not null) services.AddSingleton(options);

        return _provider = new LocalScreenDisplayProvider(
            NullLogger<LocalScreenDisplayProvider>.Instance, _screenServer, [], _broker, _venues,
            services: services.BuildServiceProvider(), redrawSettle: Settle, time: _time);
    }

    private void Connect()
    {
        var connection = Substitute.For<IScreenConnection>();
        connection.ScreenId.Returns("Screen 1");
        connection.ConnectionId.Returns("conn-a");
        _screenServer.ScreenConnected += Raise.EventWith(_screenServer, new ScreenConnectionEventArgs { Connection = connection });
    }

    private List<SetSystemAudioCommand> Sent() => [.. _screenServer.ReceivedCalls()
        .Where(call => call.GetMethodInfo().Name == nameof(IScreenServer.BroadcastCommandAsync))
        .Select(call => call.GetArguments()[0])
        .OfType<SetSystemAudioCommand>()];

    private Task<bool> WaitForSentAsync(Func<SetSystemAudioCommand, bool> matches)
        => _time.AdvanceUntilAsync(Settle, () => Sent().Any(matches));

    /// <summary>On unless turned off: what a host who never opened App Settings gets.</summary>
    [Fact]
    public void ServiceOptions_ByDefault_FollowTheComputersSound()
        => Assert.True(new LocalScreenProvider.ServiceOptions().FollowComputerSound);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScreenConnected_TellsItTheSetting(bool follow)
    {
        _options.Set(new() { FollowComputerSound = follow });
        Provider(_options);

        Connect();

        Assert.True(await WaitForSentAsync(command => command.Allowed == follow));
    }

    [Fact]
    public async Task ScreenConnected_WithNoSettingSaved_AllowsIt()
    {
        Provider(options: null);

        Connect();

        Assert.True(await WaitForSentAsync(command => command.Allowed));
    }

    [Fact]
    public async Task SettingSaved_TellsTheScreenAtOnce()
    {
        Provider(_options);
        Connect();
        Assert.True(await WaitForSentAsync(command => command.Allowed));

        _options.Set(new() { FollowComputerSound = false });

        Assert.True(await WaitForSentAsync(command => !command.Allowed));
    }

    [Fact]
    public async Task SettingSaved_Unchanged_SendsNothingMore()
    {
        Provider(_options);
        Connect();
        Assert.True(await WaitForSentAsync(command => command.Allowed));

        _options.Set(new() { FollowComputerSound = true });
        _time.Advance(Settle);
        _time.Advance(Settle);

        Assert.Single(Sent());
    }
}
