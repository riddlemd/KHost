using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.Domain.Services.MediaProviders;
using KHost.Domain.Services.Plugins;
using KHost.Domain.Services.Plugins.Secrets;
using KHost.UnitTests.Secrets;
using KHost.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace KHost.UnitTests.Domain.Services.Plugins;

public class PluginLoaderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-plugins-test-");

    private string PluginsDir => Path.Combine(_root.FullName, "plugins");

    // Windows keeps a loaded assembly mapped for the process lifetime, so entry dlls the
    // LoadAndRegister tests copied in cannot be deleted here; take what the OS will give.
    public void Dispose()
    {
        try { _root.Delete(recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    [Fact]
    public void Discover_PluginsDirectoryMissing_ReturnsEmpty()
    {
        var plugins = PluginLoader.Discover(PluginsDir, new PluginsState());

        Assert.Empty(plugins);
    }

    [Fact]
    public void Discover_FolderWithoutManifest_ReportsErrored()
    {
        Directory.CreateDirectory(Path.Combine(PluginsDir, "no-manifest"));

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Errored, plugin.Status);
        Assert.Contains("manifest.json", plugin.Error);
    }

    [Fact]
    public void Discover_InvalidManifestJson_ReportsErrored()
    {
        WriteRawManifest("broken", "{ not json");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Errored, plugin.Status);
    }

    [Fact]
    public void Discover_ManifestMissingRequiredFields_ReportsErrored()
    {
        WriteRawManifest("partial", """{ "id": "0a000000-0000-4000-8000-000000000a01", "name": "Partial" }""");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Errored, plugin.Status);
    }

    [Fact]
    public void Discover_DuplicateId_SecondReportsErrored()
    {
        WritePlugin("a-first", "0d000000-0000-4000-8000-00000000d0be");
        WritePlugin("b-second", "0d000000-0000-4000-8000-00000000d0be");

        var plugins = PluginLoader.Discover(PluginsDir, new PluginsState());

        Assert.Equal(PluginStatus.Disabled, plugins[0].Status);
        Assert.Equal(PluginStatus.Errored, plugins[1].Status);
        Assert.Contains("Duplicate", plugins[1].Error);
    }

    [Fact]
    public void Discover_NeedsANewerMinor_ReportsIncompatibleSayingKHostNeedsTheUpdate()
    {
        var host = ContractsVersion.ThisHost;

        WritePlugin("future", "0f000000-0000-4000-8000-000000f07072", contracts: $"{host.Major}.{host.Minor + 1}.0");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Incompatible, plugin.Status);
        Assert.StartsWith("Needs a newer KHost", plugin.Error);
    }

    [Theory]
    [MemberData(nameof(PluginPayloadReaderTests.ContractsThisHostRuns), MemberType = typeof(PluginPayloadReaderTests))]
    public void Discover_NeedsContractsThisHostHas_IsNotIncompatible(string contracts)
    {
        WritePlugin("in-range", "0f000000-0000-4000-8000-0000000a9e00", contracts: contracts);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Disabled, plugin.Status);
        Assert.Null(plugin.Error);
    }

    /// <summary>The direction a mismatch check written as "newer than the host" would let through. A
    /// plugin built against an older major still implements the interfaces as they were, so loading
    /// it is a <c>TypeLoadException</c> the moment the host asks for a member that has since been
    /// renamed, which is a broken start with nothing on the Plugins page to say why, rather than one
    /// row reading Incompatible.</summary>
    [Fact]
    public void Discover_NeedsAnOlderMajor_ReportsIncompatibleSayingItNeedsAnUpdate()
    {
        WritePlugin("stale", "05000000-0000-4000-8000-00000057a1e0", contracts: "0.60.0");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Incompatible, plugin.Status);
        Assert.EndsWith("it needs an update.", plugin.Error);
    }

    // MIGRATION: test of the legacy 0.61 / apiVersion 8 plugin gate; remove at contracts 2.0
    [Fact]
    public void Discover_NoDepsJsonButLegacyApiVersion8_IsNotIncompatible()
    {
        WritePlugin("legacy", "1e000000-0000-4000-8000-0000001e9ac7", contracts: null, apiVersion: 8);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Disabled, plugin.Status);
    }

    [Fact]
    public void Discover_NoDepsJsonAndNoApiVersion_ReportsIncompatibleNamingNoContracts()
    {
        WritePlugin("unknown", "0d000000-0000-4000-8000-0000000d0c0d", contracts: null);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Incompatible, plugin.Status);
        Assert.StartsWith("Names no contracts version", plugin.Error);
    }

    // MIGRATION: test of the legacy 0.61 / apiVersion 8 plugin gate; remove at contracts 2.0
    [Fact]
    public void Discover_DepsJsonNamesNewerContracts_IsIncompatibleEvenWithLegacyApiVersion8()
    {
        WritePlugin("mixed", "0e000000-0000-4000-8000-0000000e1ced", contracts: $"{ContractsVersion.ThisHost.Major + 1}.0.0", apiVersion: 8);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Incompatible, plugin.Status);
    }

    [Fact]
    public void Discover_EntryAssemblyMissing_ReportsErrored()
    {
        WritePlugin("no-dll", "00d00000-0000-4000-8000-000000000d11", createEntryAssembly: false);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Errored, plugin.Status);
        Assert.Contains("Entry assembly", plugin.Error);
    }

    [Fact]
    public void Discover_EnabledInState_ReportsEnabled()
    {
        WritePlugin("mine", "00e00000-0000-4000-8000-00000000e000");
        var state = new PluginsState { EnabledPluginIds = ["00e00000-0000-4000-8000-00000000e000"] };

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, state));

        Assert.Equal(PluginStatus.Enabled, plugin.Status);
    }

    [Fact]
    public void Discover_NotInEnabledList_ReportsDisabled()
    {
        WritePlugin("mine", "00e00000-0000-4000-8000-00000000e000");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.Equal(PluginStatus.Disabled, plugin.Status);
    }

    [Fact]
    public void LoadAndRegister_EntryAssemblyNotAnAssembly_ReportsErroredAndDoesNotThrow()
    {
        WritePlugin("garbage", "06a00000-0000-4000-8000-0000006a0ba6");
        var state = new PluginsState { EnabledPluginIds = ["06a00000-0000-4000-8000-0000006a0ba6"] };
        var plugins = PluginLoader.Discover(PluginsDir, state);
        var services = new ServiceCollection();

        PluginLoader.LoadAndRegister(services, plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.Equal(PluginStatus.Errored, plugins[0].Status);
        Assert.Empty(services);
    }

    [Fact]
    public void LoadAndRegister_RealAssemblyWithoutExtensions_LoadsWithWarning()
    {
        // Version read rather than hardcoded: it is a published package that carries a real, and
        // changing, version. Hardcoding it broke on the first contracts bump the loader was right to flag.
        var assembly = typeof(PluginManifest).Assembly;
        var directory = WritePlugin("sdk-copy", "05d00000-0000-4000-8000-0000005dc09e",
            entryAssembly: "Entry.dll", createEntryAssembly: false,
            version: assembly.GetName().Version!.ToString(3));
        File.Copy(assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState { EnabledPluginIds = ["05d00000-0000-4000-8000-0000005dc09e"] };
        var plugins = PluginLoader.Discover(PluginsDir, state);

        PluginLoader.LoadAndRegister(new ServiceCollection(), plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.Equal(PluginStatus.Loaded, plugins[0].Status);
        Assert.Contains(plugins[0].Warnings, w => w.Contains("No extension implementations"));
        // The manifest was written from the assembly's own version, so there is no drift to report.
        Assert.DoesNotContain(plugins[0].Warnings, w => w.Contains("differs from assembly version"));
    }

    [Fact]
    public void LoadAndRegister_AssemblyWithExtensions_RecordsOneCapabilityPerInterface()
    {
        // KHost.Domain is a real assembly holding every extension shape, and nine rotation modes,
        // enough to prove the label is per interface, not per implementation.
        var directory = WritePlugin("domain-copy", "0ca00000-0000-4000-8000-0000000cab11", entryAssembly: "Entry.dll", createEntryAssembly: false);
        File.Copy(typeof(LocalMediaProvider).Assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState { EnabledPluginIds = ["0ca00000-0000-4000-8000-0000000cab11"] };
        var plugins = PluginLoader.Discover(PluginsDir, state);

        PluginLoader.LoadAndRegister(new ServiceCollection(), plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.Equal(PluginStatus.Loaded, plugins[0].Status);
        Assert.Equal(["Media provider", "Queue rotation", "Break music", "Display provider"], plugins[0].Capabilities);
    }

    // A plugin's break music provider has to land in the container under the interface the service
    // resolves, or it loads, shows its capability on the Plugins page, and is never offered.
    [Fact]
    public void LoadAndRegister_AssemblyWithABreakMusicProvider_RegistersItForResolution()
    {
        var directory = WritePlugin("break-music", "0cd00000-0000-4000-8000-0000000cadd0", entryAssembly: "Entry.dll", createEntryAssembly: false);
        File.Copy(typeof(LocalMediaProvider).Assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState { EnabledPluginIds = ["0cd00000-0000-4000-8000-0000000cadd0"] };
        var plugins = PluginLoader.Discover(PluginsDir, state);
        var services = new ServiceCollection();

        PluginLoader.LoadAndRegister(services, plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.Contains(services, d => d.ServiceType == typeof(IBreakMusicProvider));
    }

    // A type that is both a provider and a button handler must be ONE object, or signing in
    // through the button would not sign in the searches.
    [Fact]
    public void LoadAndRegister_TypeImplementingTwoExtensionInterfaces_ResolvesToOneSharedInstance()
    {
        using var provider = LoadDoubleAssembly("0e100000-0000-4000-8000-00000000e101");

        var asMediaProvider = provider.GetServices<IMediaProvider>()
            .Single(p => p.GetType().Name == nameof(SharedInstanceExtensionDouble));
        var asButtonHandler = provider.GetServices<IPluginButtonHandler>()
            .Single(h => h.GetType().Name == nameof(SharedInstanceExtensionDouble));
        var asGate = provider.GetServices<IMediaPlaybackGate>()
            .Single(g => g.GetType().Name == nameof(SharedInstanceExtensionDouble));

        Assert.Same(asMediaProvider, asButtonHandler);
        Assert.Same(asMediaProvider, asGate);
    }

    // A warning one part of a plugin still holds must not be cleared by another part, which needs
    // every part to share one context and so one record of who added which warning.
    [Fact]
    public void LoadAndRegister_EveryExtensionAndEntryPointOfAPlugin_SharesOneContext()
    {
        using var provider = LoadDoubleAssembly("0e400000-0000-4000-8000-00000000e404");

        var extension = provider.GetServices<IMediaProvider>()
            .Single(p => p.GetType().Name == nameof(SharedInstanceExtensionDouble));
        var extensionContext = (IPluginContext)extension.GetType().GetProperty(nameof(SharedInstanceExtensionDouble.Context))!.GetValue(extension)!;
        var entryPoints = provider.GetServices<LoadedPlugin>().ToList();

        Assert.NotEmpty(entryPoints);
        Assert.All(entryPoints, loaded => Assert.Same(extensionContext, loaded.Context));
    }

    // The Plugins page finds a button handler by plugin id through these bindings.
    [Fact]
    public void LoadAndRegister_ButtonHandler_IsBoundToItsPluginId()
    {
        const string id = "0e200000-0000-4000-8000-00000000e202";
        using var provider = LoadDoubleAssembly(id);

        var binding = Assert.Single(provider.GetServices<PluginButtonBinding>());

        Assert.Equal(id, binding.PluginId);
        Assert.Same(provider.GetServices<IMediaProvider>().Single(p => p.GetType().Name == nameof(SharedInstanceExtensionDouble)), binding.Handler);
    }

    // A provider-only plugin registers no button binding.
    [Fact]
    public void LoadAndRegister_ProviderWithoutAButtonHandler_RegistersNoBinding()
    {
        var directory = WritePlugin("no-buttons", "0e300000-0000-4000-8000-00000000e303", entryAssembly: "Entry.dll", createEntryAssembly: false);
        File.Copy(typeof(LocalMediaProvider).Assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState { EnabledPluginIds = ["0e300000-0000-4000-8000-00000000e303"] };
        var plugins = PluginLoader.Discover(PluginsDir, state);
        var services = new ServiceCollection();

        PluginLoader.LoadAndRegister(services, plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(PluginButtonBinding));
    }

    private ServiceProvider LoadDoubleAssembly(string id)
    {
        var directory = WritePlugin($"double-{id[..8]}", id, entryAssembly: "Entry.dll", createEntryAssembly: false);
        File.Copy(typeof(SharedInstanceExtensionDouble).Assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState { EnabledPluginIds = [id] };
        var plugins = PluginLoader.Discover(PluginsDir, state);
        var services = new ServiceCollection();

        // The loader asks for this outright rather than shrugging. A host that forgot to
        // register it would otherwise lose every plugin's secrets silently.
        services.AddSingleton<IPluginSecretStore>(new PluginSecretStore(new InMemorySecretStore()));
        services.AddSingleton(Substitute.For<KHost.Domain.Services.QrCodes.IQrCodeService>());
        services.AddSingleton(Substitute.For<KHost.Abstractions.Messaging.IMessageBroker>());
        services.AddSingleton(Substitute.For<IFlashService>());
        services.AddLogging();

        PluginLoader.LoadAndRegister(services, plugins, new PluginSettingsConfiguration(state.Settings));

        return services.BuildServiceProvider();
    }

    [Fact]
    public void LoadAndRegister_AssemblyWithoutExtensions_RecordsNoCapabilities()
    {
        var directory = WritePlugin("sdk-only", "0cb00000-0000-4000-8000-0000000cab00", entryAssembly: "Entry.dll", createEntryAssembly: false);
        File.Copy(typeof(PluginManifest).Assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState { EnabledPluginIds = ["0cb00000-0000-4000-8000-0000000cab00"] };
        var plugins = PluginLoader.Discover(PluginsDir, state);

        PluginLoader.LoadAndRegister(new ServiceCollection(), plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.Empty(plugins[0].Capabilities);
    }

    [Fact]
    public void LoadAndRegister_DisabledPlugin_RecordsNoCapabilities()
    {
        var directory = WritePlugin("not-enabled", "0cc00000-0000-4000-8000-0000000cacc0", entryAssembly: "Entry.dll", createEntryAssembly: false);
        File.Copy(typeof(LocalMediaProvider).Assembly.Location, Path.Combine(directory, "Entry.dll"));
        var state = new PluginsState();
        var plugins = PluginLoader.Discover(PluginsDir, state);

        PluginLoader.LoadAndRegister(new ServiceCollection(), plugins, new PluginSettingsConfiguration(state.Settings));

        Assert.Equal(PluginStatus.Disabled, plugins[0].Status);
        Assert.Empty(plugins[0].Capabilities);
    }

    [Fact]
    public void ReadState_FileMissing_ReturnsDefaults()
    {
        var state = PluginLoader.ReadState(Path.Combine(_root.FullName, "cache"));

        Assert.Empty(state.EnabledPluginIds);
    }

    [Fact]
    public void ReadState_CorruptFile_ReturnsDefaults()
    {
        var cacheDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "cache")).FullName;
        File.WriteAllText(Path.Combine(cacheDir, "plugins.json"), "{ nope");

        var state = PluginLoader.ReadState(cacheDir);

        Assert.Empty(state.EnabledPluginIds);
    }

    [Fact]
    public void ReadState_AFileThatCannotBeOpened_ReturnsDefaults_RatherThanStoppingStartup()
    {
        if (OperatingSystem.IsWindows()) return;

        var cacheDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "cache")).FullName;
        var path = Path.Combine(cacheDir, "plugins.json");
        File.WriteAllText(path, """{ "enabledPluginIds": ["khost.youtube"] }""");
        File.SetUnixFileMode(path, UnixFileMode.None);

        try
        {
            var state = PluginLoader.ReadState(cacheDir);

            Assert.Empty(state.EnabledPluginIds);
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void Discover_AManifestThatCannotBeOpened_IsAnErroredRow_RatherThanStoppingStartup()
    {
        if (OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateDirectory(Path.Combine(_root.FullName, "plugins", "locked")).FullName;
        var manifest = Path.Combine(directory, PluginLoader.ManifestFileName);
        File.WriteAllText(manifest, "{}");
        File.SetUnixFileMode(manifest, UnixFileMode.None);

        try
        {
            var plugins = PluginLoader.Discover(Path.Combine(_root.FullName, "plugins"), new PluginsState());

            Assert.Equal(PluginStatus.Errored, Assert.Single(plugins).Status);
        }
        finally
        {
            File.SetUnixFileMode(manifest, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void ReadState_ValidFile_ReadsEnabledIds()
    {
        var cacheDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "cache")).FullName;
        File.WriteAllText(Path.Combine(cacheDir, "plugins.json"), """{ "enabledPluginIds": ["khost.youtube"] }""");

        var state = PluginLoader.ReadState(cacheDir);

        Assert.Equal(["khost.youtube"], state.EnabledPluginIds);
    }

    [Fact]
    public void Icon_AnImageWithinTheCap_IsUsable()
    {
        var directory = WritePluginWithIcon("with-icon", PluginIcon.ImageSpecifier);
        WritePng(directory, 128, 128);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.True(plugin.HasIconImage);
        Assert.Empty(plugin.Warnings);
    }

    /// <summary>One pixel over on either axis; the cap is about what is handed to the host.</summary>
    [Theory]
    [InlineData(129, 128)]
    [InlineData(128, 129)]
    public void Icon_AnImageOverTheCap_IsRefusedAndSaysWhy(int width, int height)
    {
        var directory = WritePluginWithIcon("too-big", PluginIcon.ImageSpecifier);
        WritePng(directory, width, height);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.False(plugin.HasIconImage);
        Assert.Contains(plugin.Warnings, w => w.Contains($"{width}x{height}"));
    }

    [Fact]
    public void Icon_AFileThatIsNotAPng_IsRefused()
    {
        var directory = WritePluginWithIcon("not-a-png", PluginIcon.ImageSpecifier);
        File.WriteAllText(Path.Combine(directory, PluginIcon.FileName),
            "GIF89a followed by well over twenty-four bytes of nothing in particular");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.False(plugin.HasIconImage);
        Assert.Contains(plugin.Warnings, w => w.Contains("not a PNG"));
    }

    /// <summary>Shipping no image is the author's mistake; the row still draws on a glyph.</summary>
    [Fact]
    public void Icon_AnImageAskedForButNotShipped_WarnsRatherThanFailingTheLoad()
    {
        WritePluginWithIcon("no-file", PluginIcon.ImageSpecifier);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.False(plugin.HasIconImage);
        Assert.NotEqual(PluginStatus.Errored, plugin.Status);
        Assert.Contains(plugin.Warnings, w => w.Contains(PluginIcon.FileName) && w.Contains("missing"));
    }

    /// <summary>A glyph name is not the image specifier, so the file beside it is never looked at.</summary>
    [Fact]
    public void Icon_AGlyphName_LeavesTheImageAlone()
    {
        var directory = WritePluginWithIcon("glyph", "search");
        WritePng(directory, 16, 16);

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.False(plugin.HasIconImage);
        Assert.Equal("search", plugin.Manifest!.Icon);
    }

    [Fact]
    public void Icon_NotSpecified_LeavesTheRowOnAGlyph()
    {
        WritePlugin("plain", "11111111-1111-1111-1111-111111111111");

        var plugin = Assert.Single(PluginLoader.Discover(PluginsDir, new PluginsState()));

        Assert.False(plugin.HasIconImage);
        Assert.Null(plugin.Manifest!.Icon);
    }

    private string WritePluginWithIcon(string folder, string icon)
    {
        var manifest = new
        {
            id = Guid.NewGuid().ToString(),
            name = folder,
            version = "1.0.0",
            entryAssembly = "Plugin.dll",
            icon,
        };
        var directory = WriteRawManifest(folder, JsonSerializer.Serialize(manifest));

        File.WriteAllText(Path.Combine(directory, "Plugin.dll"), "not a real assembly");
        File.WriteAllText(Path.Combine(directory, "Plugin.deps.json"), PluginDepsJson.For(ContractsVersion.ThisHost.ToString()));

        return directory;
    }

    /// <summary>Just a signature and an IHDR; the loader reads dimensions from a fixed offset.</summary>
    private static void WritePng(string directory, int width, int height)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        bytes.AddRange([0, 0, 0, 13]);
        bytes.AddRange("IHDR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(width).Reverse());
        bytes.AddRange(BitConverter.GetBytes(height).Reverse());

        File.WriteAllBytes(Path.Combine(directory, PluginIcon.FileName), [.. bytes]);
    }

    /// <param name="contracts">The KHost.Abstractions version the plugin's .deps.json names; null
    /// writes no .deps.json. Defaults to this host's own.</param>
    private string WritePlugin(string folder, string id, string? contracts = ThisHostsContracts, int? apiVersion = null,
        string entryAssembly = "Plugin.dll", bool createEntryAssembly = true, string version = "1.0.0")
    {
        var manifest = new
        {
            id,
            name = id,
            version,
            entryAssembly,
            apiVersion,
        };
        var directory = WriteRawManifest(folder, JsonSerializer.Serialize(manifest));

        if (createEntryAssembly)
            File.WriteAllText(Path.Combine(directory, entryAssembly), "not a real assembly");

        if (contracts is not null)
            File.WriteAllText(PluginRequirements.DepsJsonPath(directory, new PluginManifest
            {
                Id = Guid.Parse(id), Name = id, Version = version, EntryAssembly = entryAssembly,
            }), PluginDepsJson.For(contracts == ThisHostsContracts ? ContractsVersion.ThisHost.ToString() : contracts));

        return directory;
    }

    // A const stand-in, since an optional parameter cannot default to a value read at run time.
    private const string ThisHostsContracts = "this-host";

    private string WriteRawManifest(string folder, string json)
    {
        var directory = Directory.CreateDirectory(Path.Combine(PluginsDir, folder)).FullName;

        File.WriteAllText(Path.Combine(directory, PluginLoader.ManifestFileName), json);

        return directory;
    }
}
