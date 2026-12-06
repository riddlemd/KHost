using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.Domain.Services.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.Domain.Services.Plugins;

/// <summary>A plugin can ship Sound Board clips: audio files the host serves from the plugin's folder,
/// from a plugin that may carry nothing else (a sound pack).</summary>
public sealed class PluginSoundDiscoveryTests : IDisposable
{
    private const string Id = "50000000-0000-4000-8000-0000000005a1";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-plugin-sounds-");

    private string PluginsDir => Path.Combine(_root.FullName, "plugins");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); }
        catch (IOException) { }
    }

    private string WriteSoundPlugin(string soundsJson, params (string File, int Bytes)[] files)
    {
        var folder = Path.Combine(PluginsDir, "pub-pack");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, PluginLoader.ManifestFileName), $$"""
            { "id": "{{Id}}", "name": "Pub Pack", "version": "1.0.0", "sounds": {{soundsJson}} }
            """);
        foreach (var (file, bytes) in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[bytes]);
        }
        return folder;
    }

    private DiscoveredPlugin DiscoverEnabled()
        => Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState { EnabledPluginIds = [Id] }));

    /// <summary>No .dll and no themes: a plugin that only carries sounds is not broken for lacking code.</summary>
    [Fact]
    public void ASoundOnlyPlugin_IsFound_WithItsSound()
    {
        WriteSoundPlugin("""[{ "name": "Last orders bell", "file": "sounds/last-orders.mp3" }]""", ("sounds/last-orders.mp3", 100));

        var plugin = DiscoverEnabled();

        Assert.Equal(PluginStatus.Enabled, plugin.Status);
        var sound = Assert.Single(plugin.Sounds);
        Assert.Equal("last-orders", sound.Id);
        Assert.Equal("Last orders bell", sound.Name);
        Assert.Equal(Path.Combine(plugin.Directory, "sounds", "last-orders.mp3"), sound.Path);
        Assert.Empty(plugin.Warnings);
    }

    [Fact]
    public void ASoundWithNoName_IsNamedAfterItsFile()
    {
        WriteSoundPlugin("""[{ "file": "glass-clink.ogg" }]""", ("glass-clink.ogg", 10));

        Assert.Equal("Glass Clink", Assert.Single(DiscoverEnabled().Sounds).Name);
    }

    [Theory]
    [InlineData("bell.mp3")]
    [InlineData("bell.m4a")]
    [InlineData("bell.aac")]
    [InlineData("bell.ogg")]
    [InlineData("bell.opus")]
    [InlineData("bell.wav")]
    [InlineData("bell.flac")]
    [InlineData("bell.MP3")]
    public void EachAudioTypeThePageCanPlay_IsTaken(string file)
    {
        WriteSoundPlugin($$"""[{ "file": "{{file}}" }]""", (file, 10));

        Assert.Equal("bell", Assert.Single(DiscoverEnabled().Sounds).Id);
    }

    /// <summary>Each refused sound is told to the author on the Plugins page; the rest still load.</summary>
    [Theory]
    [InlineData("../outside.mp3", "outside the plugin folder")]
    [InlineData("/etc/hosts.mp3", "outside the plugin folder")]
    [InlineData("notes.txt", "not an audio file")]
    [InlineData("song.mp4", "not an audio file")]
    [InlineData("missing.mp3", "is missing")]
    [InlineData("Bad Name!.mp3", "letters, digits and dashes")]
    public void ABadSoundFile_IsAWarning_AndLeftOut(string file, string expected)
    {
        WriteSoundPlugin($$"""[{ "file": "{{file}}" }, { "file": "good.mp3" }]""",
            ("good.mp3", 10), ("notes.txt", 1), ("song.mp4", 1), ("Bad Name!.mp3", 1));
        File.WriteAllBytes(Path.Combine(PluginsDir, "outside.mp3"), [1]);

        var plugin = DiscoverEnabled();

        Assert.Equal("good", Assert.Single(plugin.Sounds).Id);
        Assert.Contains(plugin.Warnings, w => w.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void AnOversizedSoundFile_IsAWarning_AndLeftOut()
    {
        WriteSoundPlugin("""[{ "file": "huge.wav" }]""", ("huge.wav", PluginSoundFile.MaxBytes + 1));

        var plugin = DiscoverEnabled();

        Assert.Empty(plugin.Sounds);
        Assert.Contains(plugin.Warnings, w => w.Contains("larger than", StringComparison.Ordinal));
    }

    [Fact]
    public void TwoSoundsOfOneId_KeepTheFirst()
    {
        WriteSoundPlugin("""[{ "file": "a/bell.mp3" }, { "file": "b/bell.ogg" }]""", ("a/bell.mp3", 1), ("b/bell.ogg", 1));

        var plugin = DiscoverEnabled();

        Assert.Equal(Path.Combine(plugin.Directory, "a", "bell.mp3"), Assert.Single(plugin.Sounds).Path);
        Assert.Contains(plugin.Warnings, w => w.Contains("twice", StringComparison.Ordinal));
    }

    /// <summary>A pack switched off still lists its sounds, so a pad pointing at one can say which.</summary>
    [Fact]
    public void ASoundPackThatIsOff_StillListsItsSounds()
    {
        WriteSoundPlugin("""[{ "file": "bell.mp3" }]""", ("bell.mp3", 1));

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Disabled, plugin.Status);
        Assert.Single(plugin.Sounds);
    }

    /// <summary>Loading has nothing to scan; the row still says what it brought.</summary>
    [Fact]
    public void ASoundOnlyPlugin_Loads_AndListsSoundsAsWhatItOffers()
    {
        WriteSoundPlugin("""[{ "file": "bell.mp3" }]""", ("bell.mp3", 1));
        var plugins = PluginLoader.Discover(PluginsDir, new PluginsState { EnabledPluginIds = [Id] });

        PluginLoader.LoadAndRegister(new ServiceCollection(), plugins, new PluginSettingsConfiguration());

        var plugin = Assert.Single(plugins);
        Assert.Equal(PluginStatus.Loaded, plugin.Status);
        Assert.Contains("Sounds", plugin.Capabilities);
    }

    /// <summary>A host older than sound packs would find nothing it knows in one; it must refuse it as
    /// needing a newer KHost, not load an empty plugin.</summary>
    [Fact]
    public void ASoundPack_NeedsTheContractsThatIntroducedSounds()
    {
        var folder = WriteSoundPlugin("""[{ "file": "bell.mp3" }]""", ("bell.mp3", 1));

        Assert.Equal(PluginRequirements.SoundPacks, PluginRequirements.ReadFromFolder(folder, PluginLoader.ReadManifest(folder)!));
        Assert.Equal(ContractsVersion.Parse("1.4.0"), PluginRequirements.SoundPacks);
        Assert.True(ContractsVersion.ThisHost.CompareTo(PluginRequirements.SoundPacks) >= 0);
    }

    /// <summary>Themes alone still need only what introduced them.</summary>
    [Fact]
    public void AThemeOnlyPlugin_StillNeedsOnlyTheContractsThatIntroducedThemes()
    {
        var folder = Path.Combine(PluginsDir, "neon");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, PluginLoader.ManifestFileName),
            $$"""{ "id": "{{Id}}", "name": "Neon", "version": "1.0.0", "themes": [{ "file": "neon.css" }] }""");

        Assert.Equal(PluginRequirements.ContentOnly, PluginRequirements.ReadFromFolder(folder, PluginLoader.ReadManifest(folder)!));
    }
}
