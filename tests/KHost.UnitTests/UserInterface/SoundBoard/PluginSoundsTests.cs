using KHost.Abstractions.Models.Plugins;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.SoundBoards;

/// <summary>Where a pack's clip is played from: only a loaded pack's own, declared sound; the request
/// never names a file.</summary>
public class PluginSoundsTests
{
    private const string PackId = "50000000-0000-4000-8000-0000000005c1";

    private static DiscoveredPlugin Pack(PluginStatus status)
    {
        var pack = new DiscoveredPlugin
        {
            Directory = "/plugins/pub-pack",
            Manifest = new PluginManifest { Id = Guid.Parse(PackId), Name = "Pub Pack", Version = "1.0.0" },
            Status = status,
        };
        pack.Sounds.Add(new PluginSoundFile("bell", "Bell", "/plugins/pub-pack/bell.mp3"));
        return pack;
    }

    [Fact]
    public void ALoadedPacksSound_IsServedFromItsOwnFile()
        => Assert.Equal("/plugins/pub-pack/bell.mp3", PluginSounds.PathFor([Pack(PluginStatus.Loaded)], PackId, "bell"));

    [Fact]
    public void ThePacksIdIsMatched_WhateverItsCase()
        => Assert.NotNull(PluginSounds.PathFor([Pack(PluginStatus.Loaded)], PackId.ToUpperInvariant(), "bell"));

    [Theory]
    [InlineData(PluginStatus.Enabled)]
    [InlineData(PluginStatus.Disabled)]
    [InlineData(PluginStatus.Errored)]
    public void APackThatIsNotLoaded_ServesNothing(PluginStatus status)
        => Assert.Null(PluginSounds.PathFor([Pack(status)], PackId, "bell"));

    [Theory]
    [InlineData("gong")]
    [InlineData("../bell")]
    [InlineData("bell.mp3")]
    public void ASoundThePackNeverDeclared_ServesNothing(string soundId)
        => Assert.Null(PluginSounds.PathFor([Pack(PluginStatus.Loaded)], PackId, soundId));

    [Fact]
    public void AnUnknownPack_ServesNothing()
        => Assert.Null(PluginSounds.PathFor([Pack(PluginStatus.Loaded)], Guid.NewGuid().ToString(), "bell"));

    [Fact]
    public void APacksSound_IsPlayedFromItsRoute()
        => Assert.Equal($"/plugins/{PackId}/sounds/bell", PluginSounds.UrlFor(PackId, "bell"));
}
