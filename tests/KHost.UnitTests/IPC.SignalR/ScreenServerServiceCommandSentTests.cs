using System.Security.Cryptography;
using KHost.IPC.SignalR;
using KHost.IPC.SignalR.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace KHost.UnitTests.IPC.SignalR;

/// <summary>The copy of the screen's commands the host display follows by: raised for what the link
/// took, in the screen's order, as the host gave it, and never at the screen's cost.</summary>
public class ScreenServerServiceCommandSentTests
{
    private readonly IHubContext<ScreenHub> _hubContext = Substitute.For<IHubContext<ScreenHub>>();
    private readonly IHubClients _clients = Substitute.For<IHubClients>();
    private readonly ISingleClientProxy _singleClient = Substitute.For<ISingleClientProxy>();
    private readonly FakeKeyStore _keys = new();
    private readonly ScreenServerService _service;
    private readonly List<ScreenCommandSentEventArgs> _sent = [];

    public ScreenServerServiceCommandSentTests()
    {
        _clients.Client(Arg.Any<string>()).Returns(_singleClient);
        _hubContext.Clients.Returns(_clients);
        _service = new ScreenServerService(_hubContext, _keys);
        _service.CommandSent += (_, e) => _sent.Add(e);
    }

    private void Register(string connectionId, string screenId, string? hostAddress = null)
    {
        IHubCallback callback = _service;
        var nonce = callback.BeginSession(connectionId);
        var key = RandomNumberGenerator.GetBytes(32);
        _keys.Set(screenId, key);
        var payload = RegisterPayload.From(ScreenCapabilities.None).ToJson();
        var mac = ScreenMessageAuth.Sign(key, nonce, 1, payload);
        Assert.Null(callback.TryRegisterScreen(connectionId, hostAddress, new SignedEnvelope(screenId, 1, payload, mac).ToJson()));
    }

    [Fact]
    public async Task ACommandTheScreenTook_IsRaisedInOrder()
    {
        Register("conn-a", "Screen 1");
        var load = new LoadMediaCommand { StreamUrl = "http://localhost:5251/media/s/stream.m3u8" };
        var play = new PlayCommand();

        await _service.BroadcastCommandAsync(load);
        await _service.SendCommandAsync("Screen 1", play);

        Assert.Equal([load, play], _sent.Select(e => e.Command));
        Assert.All(_sent, e => Assert.Equal("Screen 1", e.ScreenId));
    }

    // The copy is the host's command, not the one rewritten for the address the screen reached the host on.
    [Fact]
    public async Task ALoadRewrittenForTheScreen_IsRaisedAsTheHostGaveIt()
    {
        Register("conn-a", "Screen 1", hostAddress: "192.168.1.20");
        var load = new LoadMediaCommand { StreamUrl = "http://localhost:5251/media/s/stream.m3u8" };

        await _service.BroadcastCommandAsync(load);

        Assert.Same(load, Assert.Single(_sent).Command);
    }

    [Fact]
    public async Task NoScreenRegistered_RaisesNothing()
    {
        await _service.BroadcastCommandAsync(new PlayCommand());

        Assert.Empty(_sent);
    }

    [Fact]
    public async Task AScreenStillRegistering_RaisesNothing()
    {
        ((IHubCallback)_service).BeginSession("conn-a");

        Assert.False(await _service.SendCommandAsync("Screen 1", new PlayCommand()));
        Assert.Empty(_sent);
    }

    // A failing copy must never cost the room its command.
    [Fact]
    public async Task AHandlerThatThrows_LeavesTheSendStanding()
    {
        Register("conn-a", "Screen 1");
        _service.CommandSent += (_, _) => throw new InvalidOperationException("broken copy");

        Assert.True(await _service.SendCommandAsync("Screen 1", new PlayCommand()));
        await _singleClient.Received(1).SendCoreAsync(Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
        Assert.Single(_sent);
    }

    private sealed class FakeKeyStore : IScreenKeyStore
    {
        private readonly Dictionary<string, byte[]> _keys = [];

        public void Set(string screenId, byte[] key) => _keys[screenId] = key;

        public Task<string> ProvisionAsync(string screenId, CancellationToken cancellationToken = default)
        {
            _keys[screenId] = RandomNumberGenerator.GetBytes(32);
            return Task.FromResult($"/keys/{screenId}.key");
        }

        public byte[]? GetKey(string screenId) => _keys.GetValueOrDefault(screenId);

        public void Revoke(string screenId) => _keys.Remove(screenId);
    }
}
