using System.Net;
using KHost.IPC.SignalR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;

namespace KHost.UnitTests.IPC.SignalR;

public class ScreenHubTests
{
    private readonly IHubCallback _callback = Substitute.For<IHubCallback>();
    private readonly HubCallerContext _context = Substitute.For<HubCallerContext>();
    private readonly IHubCallerClients _clients = Substitute.For<IHubCallerClients>();
    private readonly ISingleClientProxy _caller = Substitute.For<ISingleClientProxy>();
    private readonly CancellationTokenSource _stopping = new();
    private readonly ScreenHub _hub;

    public ScreenHubTests()
    {
        _context.ConnectionId.Returns("conn-a");
        _clients.Caller.Returns(_caller);
        _callback.BeginSession("conn-a").Returns("nonce-xyz");
        var lifetime = Substitute.For<Microsoft.Extensions.Hosting.IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(_stopping.Token);
        _hub = new ScreenHub(_callback, lifetime, Microsoft.Extensions.Logging.Abstractions.NullLogger<ScreenHub>.Instance) { Context = _context, Clients = _clients };
    }

    [Fact]
    public async Task Given_TheHostIsStopping_When_AScreenConnects_Then_ItIsAbortedBeforeTakingASlotOrASession()
    {
        // Given
        _callback.TryAcquireConnectionSlot("conn-a", Arg.Any<bool>(), Arg.Any<Action>()).Returns(true);
        _stopping.Cancel();

        // When
        await _hub.OnConnectedAsync();

        // Then
        _context.Received(1).Abort();
        _callback.DidNotReceive().TryAcquireConnectionSlot(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<Action>());
        _callback.DidNotReceive().BeginSession(Arg.Any<string>());
    }

    [Fact]
    public async Task OnConnectedAsync_WithASlotAvailable_SendsTheSessionNonce()
    {
        _callback.TryAcquireConnectionSlot("conn-a", Arg.Any<bool>(), Arg.Any<Action>()).Returns(true);

        await _hub.OnConnectedAsync();

        _context.DidNotReceive().Abort();
        // The nonce the screen must sign every message with, sent before it registers.
        await _caller.Received(1).SendCoreAsync(
            "Session",
            Arg.Is<object?[]>(a => a.Length == 1 && (string)a[0]! == "nonce-xyz"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnConnectedAsync_BeyondTheConnectionCap_AbortsBeforeBeginningASession()
    {
        _callback.TryAcquireConnectionSlot("conn-a", Arg.Any<bool>(), Arg.Any<Action>()).Returns(false);

        await _hub.OnConnectedAsync();

        _context.Received(1).Abort();
        _callback.DidNotReceive().BeginSession(Arg.Any<string>());
    }

    /// <summary>Puts the connection's remote address where the hub reads it.</summary>
    private void ConnectingFrom(string address)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        var features = new FeatureCollection();
        features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
        _context.Features.Returns(features);
    }

    private sealed class HttpContextFeature : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task OnConnectedAsync_FromThisMachine_AsksForALoopbackSlot(string address)
    {
        ConnectingFrom(address);
        _callback.TryAcquireConnectionSlot("conn-a", Arg.Any<bool>(), Arg.Any<Action>()).Returns(true);

        await _hub.OnConnectedAsync();

        _callback.Received(1).TryAcquireConnectionSlot("conn-a", true, Arg.Any<Action>());
    }

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("::ffff:192.168.1.20")]
    public async Task OnConnectedAsync_FromTheNetwork_AsksForAnOrdinarySlot(string address)
    {
        ConnectingFrom(address);
        _callback.TryAcquireConnectionSlot("conn-a", Arg.Any<bool>(), Arg.Any<Action>()).Returns(true);

        await _hub.OnConnectedAsync();

        _callback.Received(1).TryAcquireConnectionSlot("conn-a", false, Arg.Any<Action>());
    }

    /// <summary>The server calls it from its deadline timer, long after this hub instance is gone.</summary>
    [Fact]
    public async Task OnConnectedAsync_HandsTheSlotAWayToDropThisConnection()
    {
        Action? abort = null;
        _callback.TryAcquireConnectionSlot("conn-a", Arg.Any<bool>(), Arg.Do<Action>(a => abort = a)).Returns(true);

        await _hub.OnConnectedAsync();
        _context.DidNotReceive().Abort();
        abort!();

        _context.Received(1).Abort();
    }

    [Fact]
    public async Task RegisterScreenAsync_ThatDoesNotVerify_AbortsTheConnection()
    {
        _callback.TryRegisterScreen("conn-a", Arg.Any<string?>(), "bad-envelope").Returns("its registration could not be read");

        await _hub.RegisterScreenAsync("bad-envelope");

        _context.Received(1).Abort();
    }

    [Fact]
    public async Task RegisterScreenAsync_Refused_SendsTheReasonToTheCallerBeforeAborting()
    {
        _callback.TryRegisterScreen("conn-a", Arg.Any<string?>(), "bad-envelope").Returns("1 of 1 screens are already registered");

        await _hub.RegisterScreenAsync("bad-envelope");

        // Sent first: a screen told nothing before the abort reads it as a lost connection rather
        // than the refusal it actually was.
        await _caller.Received(1).SendCoreAsync(
            "RegistrationRefused",
            Arg.Is<object?[]>(a => a.Length == 1 && (string)a[0]! == "1 of 1 screens are already registered"),
            Arg.Any<CancellationToken>());
        _context.Received(1).Abort();
    }

    [Fact]
    public async Task RegisterScreenAsync_Accepted_NeverSendsARefusalOrAborts()
    {
        _callback.TryRegisterScreen("conn-a", Arg.Any<string?>(), "good-envelope").Returns((string?)null);

        await _hub.RegisterScreenAsync("good-envelope");

        await _caller.DidNotReceiveWithAnyArgs().SendCoreAsync(default!, default!, default);
        _context.DidNotReceive().Abort();
    }

    [Fact]
    public void ReceiveStateAsync_ThatDoesNotVerify_AbortsTheConnection()
    {
        _callback.TryAcceptState("conn-a", "bad-envelope").Returns(false);

        _hub.ReceiveStateAsync("bad-envelope");

        _context.Received(1).Abort();
    }

    [Fact]
    public void EchoClock_FromAnUnauthenticatedConnection_Aborts()
    {
        _callback.IsAuthenticated("conn-a").Returns(false);

        var ticks = _hub.EchoClock();

        Assert.Equal(0, ticks);
        _context.Received(1).Abort();
    }

    [Fact]
    public void EchoClock_FromAnAuthenticatedConnection_ReturnsTheClock()
    {
        _callback.IsAuthenticated("conn-a").Returns(true);

        Assert.True(_hub.EchoClock() > 0);
        _context.DidNotReceive().Abort();
    }

    [Fact]
    public void OnDisconnectedAsync_ReleasesTheConnectionSlot()
    {
        _hub.OnDisconnectedAsync(exception: null);

        _callback.Received(1).ReleaseConnectionSlot("conn-a");
    }

    [Fact]
    public void OnDisconnectedAsync_NotifiesScreenDisconnection()
    {
        _hub.OnDisconnectedAsync(exception: null);

        _callback.Received(1).OnScreenDisconnected("conn-a");
    }
}
