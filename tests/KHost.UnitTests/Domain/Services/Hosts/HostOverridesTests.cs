using System.Text.Json.Nodes;
using KHost.Domain.Services.Hosts;

namespace KHost.UnitTests.Domain.Services.Hosts;

/// <summary>Changing some of a host's own settings starts from what is stored now, not from what a
/// dialog or the dashboard read earlier: a setting changed from another console in between stays.</summary>
public class HostOverridesTests
{
    private static readonly Guid Mike = Guid.NewGuid();
    private readonly IHostsService _hosts = Substitute.For<IHostsService>();
    private JsonObject? _saved;

    public HostOverridesTests()
    {
        _hosts.SaveOverridesAsync(Mike, Arg.Do<JsonObject>(o => _saved = o)).Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task Update_SetsTheChanged_ReleasesTheReleased_AndKeepsTheRestAsStored()
    {
        Stored(new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false, ["MarqueeMessage"] = "Hi" });

        await _hosts.UpdateOverridesAsync(Mike, new JsonObject { ["TippingEnabled"] = true, ["QrCodeOffset"] = 4 },
            released: ["MarqueeMessage"]);

        Assert.Equal(-80, _saved!["LyricsOffsetMilliseconds"]!.GetValue<int>());
        Assert.True(_saved["TippingEnabled"]!.GetValue<bool>());
        Assert.Equal(4, _saved["QrCodeOffset"]!.GetValue<int>());
        Assert.False(_saved.ContainsKey("MarqueeMessage"));
    }

    [Fact]
    public async Task Update_NothingChangedOrReleased_SavesNothing()
    {
        Stored(new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });

        await _hosts.UpdateOverridesAsync(Mike, new JsonObject(), released: ["MarqueeMessage"]);

        await _hosts.DidNotReceiveWithAnyArgs().SaveOverridesAsync(default, default!);
    }

    private void Stored(JsonObject overrides)
        => _hosts.ReadOverridesAsync(Mike).Returns(_ => Task.FromResult((JsonObject)overrides.DeepClone()));
}
