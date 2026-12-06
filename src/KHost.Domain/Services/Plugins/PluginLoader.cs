using KHost.Abstractions.Messaging;
using System.Buffers.Binary;
using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.Common.Plugins;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Reflection;
using System.Text.Json;

namespace KHost.Domain.Services.Plugins;

/// <summary>Runs before the container is built: no DI, so failures land on DiscoveredPlugin.</summary>
public static partial class PluginLoader
{
    public const string ManifestFileName = "manifest.json";

    /// <summary>Every plugin-facing interface the loader binds: each one the contracts mark
    /// <see cref="PluginExtensionPointAttribute"/>, and no other.</summary>
    /// <remarks>Read from the contracts, so a new extension point is bound the moment it is marked;
    /// <c>PluginExtensionInterfaceTests</c> fails on any interface the host collects that is not.</remarks>
    internal static readonly Type[] ExtensionInterfaces = typeof(PluginExtensionPointAttribute).Assembly.GetExportedTypes()
        .Where(type => type.IsInterface && type.GetCustomAttribute<PluginExtensionPointAttribute>() is not null)
        .OrderBy(type => type.FullName, StringComparer.Ordinal)
        .ToArray();

    /// <summary>The extension points the Plugins page names as things a plugin provides to the show,
    /// in the order the row lists them.</summary>
    private static readonly (Type Interface, string Capability)[] CapabilityInterfaces = ExtensionInterfaces
        .Select(type => (Type: type, Point: type.GetCustomAttribute<PluginExtensionPointAttribute>()!))
        .Where(pair => pair.Point.Capability is not null)
        .OrderBy(pair => pair.Point.Order)
        .Select(pair => (pair.Type, pair.Point.Capability!))
        .ToArray();

    private static readonly DeclaredFileRules ThemeFiles = new(
        "Theme",
        extension => string.Equals(extension, ".css", StringComparison.OrdinalIgnoreCase),
        "is not a .css file",
        PluginThemeFile.MaxBytes,
        $"{PluginThemeFile.MaxBytes / 1024} KB");

    private static readonly DeclaredFileRules SoundFiles = new(
        "Sound",
        PluginSoundFile.ContentTypes.ContainsKey,
        $"is not an audio file the Sound Board can play ({string.Join(", ", PluginSoundFile.ContentTypes.Keys)})",
        PluginSoundFile.MaxBytes,
        $"{PluginSoundFile.MaxBytes / (1024 * 1024)} MB");

    public static PluginsState ReadState(string cacheDirectory)
    {
        var filePath = JsonFileCacheService.PathFor(cacheDirectory, PluginsState.CacheKey);

        try
        {
            if (!File.Exists(filePath))
                return new PluginsState();

            return JsonSerializer.Deserialize<PluginsState>(File.ReadAllText(filePath), JsonSerializerOptions.Web) ?? new PluginsState();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or unopenable state file (held by a sync client or antivirus) means every
            // plugin shows as Disabled rather than the app dying. Nothing is written back here, and
            // PluginsService refuses to save over a file it cannot read.
            return new PluginsState();
        }
    }

    /// <summary>Reads the manifest in a plugin folder; null for a file holding JSON <c>null</c>.</summary>
    /// <remarks>Throws as the file and JSON readers do: each caller decides what a bad manifest
    /// means for it (an errored row, a refused install, a folder skipped).</remarks>
    internal static PluginManifest? ReadManifest(string pluginDirectory) => ReadManifest(pluginDirectory, out _);

    /// <inheritdoc cref="ReadManifest(string)"/>
    /// <param name="pluginDirectory">The plugin's folder.</param>
    /// <param name="skipped">One line per list that held a <c>null</c> entry, for the plugin's Warnings.</param>
    /// <remarks>A list written out as <c>null</c> reads as empty and a <c>null</c> entry is dropped, so
    /// every reader past this point can take the lists as whole: an author's slip in one plugin must not
    /// stop KHost starting.</remarks>
    internal static PluginManifest? ReadManifest(string pluginDirectory, out IReadOnlyList<string> skipped)
    {
        var manifest = JsonSerializer.Deserialize<PluginManifest>(
            File.ReadAllText(Path.Combine(pluginDirectory, ManifestFileName)), JsonSerializerOptions.Web);

        var notes = new List<string>();
        skipped = notes;
        if (manifest is null) return null;

        manifest.Settings = Whole(manifest.Settings, "settings", notes);
        manifest.Buttons = Whole(manifest.Buttons, "buttons", notes);
        manifest.ImportFormats = Whole(manifest.ImportFormats, "importFormats", notes);
        manifest.Themes = Whole(manifest.Themes, "themes", notes);
        manifest.Sounds = Whole(manifest.Sounds, "sounds", notes);

        return manifest;
    }

    private static List<T> Whole<T>(List<T>? list, string name, List<string> notes) where T : class
    {
        if (list is null) return [];

        var removed = list.RemoveAll(entry => entry is null);
        if (removed > 0)
            notes.Add($"The \"{name}\" list in {ManifestFileName} has {(removed == 1 ? "an empty entry" : $"{removed} empty entries")}; skipped.");

        return list;
    }

    public static List<DiscoveredPlugin> Discover(string pluginsDirectory, PluginsState state)
    {
        var plugins = new List<DiscoveredPlugin>();

        if (!Directory.Exists(pluginsDirectory))
            return plugins;

        var seenIds = new HashSet<Guid>();

        foreach (var directory in Directory.GetDirectories(pluginsDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            DiscoveredPlugin plugin;

            // The last guard: whatever a folder holds that the checks below did not foresee errors that
            // plugin alone. Thrown from here it would stop KHost starting, every other plugin with it.
            try
            {
                plugin = DiscoverOne(directory, state, seenIds);
            }
            catch (Exception ex)
            {
                plugin = Errored(directory, null, $"KHost could not read this plugin: {ex.Message}");
            }

            plugins.Add(plugin);
        }

        return plugins;
    }

    public static void LoadAndRegister(IServiceCollection services, IEnumerable<DiscoveredPlugin> plugins, PluginsState state)
        => LoadAndRegister(services, plugins, new PluginSettingsConfiguration(state.Settings));

    public static void LoadAndRegister(IServiceCollection services, IEnumerable<DiscoveredPlugin> plugins, PluginSettingsConfiguration settings)
    {
        var configuration = new ConfigurationBuilder().Add(settings).Build();

        foreach (var plugin in plugins.Where(p => p.Status == PluginStatus.Enabled))
        {
            try
            {
                // A plugin of content alone has no code to load; its themes and sounds are offered all the same.
                if (!string.IsNullOrWhiteSpace(plugin.Manifest!.EntryAssembly))
                    LoadOne(services, plugin, settings, configuration);

                if (plugin.Themes.Count > 0)
                    plugin.Capabilities.Add("Themes");

                if (plugin.Sounds.Count > 0)
                    plugin.Capabilities.Add("Sounds");

                plugin.Status = PluginStatus.Loaded;
            }
            catch (Exception ex)
            {
                plugin.Status = PluginStatus.Errored;
                plugin.Error = ex.Message;
            }
        }
    }

    private static DiscoveredPlugin DiscoverOne(string directory, PluginsState state, HashSet<Guid> seenIds)
    {
        var manifestPath = Path.Combine(directory, ManifestFileName);

        if (!File.Exists(manifestPath))
            return Errored(directory, null, $"No {ManifestFileName} found.");

        PluginManifest manifest;
        IReadOnlyList<string> skipped;

        try
        {
            manifest = ReadManifest(directory, out skipped) ?? throw new JsonException("Manifest is empty.");
        }
        catch (JsonException ex)
        {
            return Errored(directory, null, $"Invalid {ManifestFileName}: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Errored(directory, null, $"Could not read {ManifestFileName}: {ex.Message}");
        }

        if (!seenIds.Add(manifest.Id))
            return Errored(directory, manifest, $"Duplicate plugin id '{manifest.Id}'.");

        var required = PluginRequirements.ReadFromFolder(directory, manifest);

        if (ContractsVersion.ThisHost.DescribeRefusal(required, manifest.ApiVersion) is { } refusal)
            return Incompatible(directory, manifest, refusal);

        var hasCode = !string.IsNullOrWhiteSpace(manifest.EntryAssembly);

        if (hasCode && !File.Exists(Path.Combine(directory, manifest.EntryAssembly!)))
            return Errored(directory, manifest, $"Entry assembly '{manifest.EntryAssembly}' not found.");

        // Nothing to run and nothing to offer is a broken plugin, not an empty one.
        if (!hasCode && manifest.Themes.Count == 0 && manifest.Sounds.Count == 0)
            return Errored(directory, manifest, "No entry assembly, and no themes, sounds or other content to load.");

        var plugin = new DiscoveredPlugin
        {
            Directory = directory,
            Manifest = manifest,
            Status = state.EnabledPluginIds.Contains(manifest.Id.ToString(), StringComparer.OrdinalIgnoreCase)
                ? PluginStatus.Enabled
                : PluginStatus.Disabled,
        };

        plugin.Warnings.AddRange(skipped);
        ApplyIcon(plugin, directory, manifest);
        ApplyThemes(plugin, directory, manifest);
        ApplySounds(plugin, directory, manifest);

        return plugin;
    }

    /// <summary>Keeps each declared theme that is a <c>.css</c> file inside the plugin's folder, under the size
    /// cap, with a usable id; each one refused is told to the author in Warnings.</summary>
    private static void ApplyThemes(DiscoveredPlugin plugin, string directory, PluginManifest manifest)
    {
        foreach (var (id, name, path) in KeepDeclaredFiles(plugin, directory, manifest.Themes.Select(t => (t.File, t.Name)), ThemeFiles))
            plugin.Themes.Add(new PluginThemeFile(id, name, path));
    }

    /// <summary>Keeps each declared sound that is an audio file the console can play, inside the plugin's
    /// folder, under the size cap, with a usable id; each one refused is told to the author in Warnings.</summary>
    /// <remarks>Read whether or not the plugin is enabled: a pad pointing at a pack that is off names it.</remarks>
    private static void ApplySounds(DiscoveredPlugin plugin, string directory, PluginManifest manifest)
    {
        foreach (var (id, name, path) in KeepDeclaredFiles(plugin, directory, manifest.Sounds.Select(s => (s.File, s.Name)), SoundFiles))
            plugin.Sounds.Add(new PluginSoundFile(id, name, path));
    }

    /// <summary>The one check every file a plugin declares for the host to serve goes through, in order:
    /// inside the folder, the right type, a usable id, there, under the cap, and declared once.</summary>
    private static List<(string Id, string Name, string Path)> KeepDeclaredFiles(
        DiscoveredPlugin plugin, string directory, IEnumerable<(string File, string? Name)> declaredFiles, DeclaredFileRules rules)
    {
        var root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        var kept = new List<(string Id, string Name, string Path)>();

        foreach (var declared in declaredFiles)
        {
            var file = declared.File ?? "";
            var path = Path.GetFullPath(Path.Combine(directory, file));

            // The host serves this path, so a name that steps out of the folder would serve any file.
            if (Path.IsPathRooted(file) || !path.StartsWith(root, StringComparison.Ordinal))
            {
                plugin.Warnings.Add($"{rules.Kind} '{file}' points outside the plugin folder.");
                continue;
            }

            if (!rules.AllowsExtension(Path.GetExtension(path)))
            {
                plugin.Warnings.Add($"{rules.Kind} '{file}' {rules.NotThisType}.");
                continue;
            }

            var id = Path.GetFileNameWithoutExtension(path);

            if (!ThemeIdPattern().IsMatch(id))
            {
                plugin.Warnings.Add($"{rules.Kind} '{file}': a {rules.Kind.ToLowerInvariant()}'s file name may hold only lowercase letters, digits and dashes.");
                continue;
            }

            var info = new FileInfo(path);

            if (!info.Exists)
            {
                plugin.Warnings.Add($"{rules.Kind} '{file}' is missing.");
                continue;
            }

            if (info.Length > rules.MaxBytes)
            {
                plugin.Warnings.Add($"{rules.Kind} '{file}' is larger than {rules.MaxSize}.");
                continue;
            }

            if (kept.Any(k => k.Id == id))
            {
                plugin.Warnings.Add($"{rules.Kind} '{id}' is declared twice; the first is kept.");
                continue;
            }

            var name = string.IsNullOrWhiteSpace(declared.Name) ? TitleCase(id) : declared.Name.Trim();
            kept.Add((id, name, path));
        }

        return kept;
    }

    private static string TitleCase(string id)
        => string.Join(' ', id.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial System.Text.RegularExpressions.Regex ThemeIdPattern();

    /// <summary>Settles whether a plugin image can draw, here rather than at render time.</summary>
    /// <remarks>A bad image is told to the author in Warnings, not silently swapped for a glyph.</remarks>
    private static void ApplyIcon(DiscoveredPlugin plugin, string directory, PluginManifest manifest)
    {
        if (!string.Equals(manifest.Icon, PluginIcon.ImageSpecifier, StringComparison.OrdinalIgnoreCase))
            return;

        // Joined to the plugin's own folder from a fixed name, so the manifest cannot steer it.
        var path = Path.Combine(directory, PluginIcon.FileName);

        if (!File.Exists(path))
        {
            plugin.Warnings.Add($"Manifest asks for an image icon but {PluginIcon.FileName} is missing.");
            return;
        }

        if (!TryReadPngSize(path, out var width, out var height))
        {
            plugin.Warnings.Add($"{PluginIcon.FileName} is not a PNG.");
            return;
        }

        if (width > PluginIcon.MaxDimension || height > PluginIcon.MaxDimension)
        {
            plugin.Warnings.Add(
                $"{PluginIcon.FileName} is {width}x{height}; the limit is {PluginIcon.MaxDimension}x{PluginIcon.MaxDimension}.");
            return;
        }

        plugin.HasIconImage = true;
    }

    /// <summary>Reads dimensions from the PNG's IHDR, sizing an icon with no imaging dependency.</summary>
    private static bool TryReadPngSize(string path, out int width, out int height)
    {
        width = height = 0;

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Span<byte> header = stackalloc byte[24];

        try
        {
            using var file = File.OpenRead(path);

            if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
                return false;
        }
        catch (IOException)
        {
            return false;
        }

        if (!header[..8].SequenceEqual(signature) || !header[12..16].SequenceEqual("IHDR"u8))
            return false;

        width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
        height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);

        return width > 0 && height > 0;
    }

    private static void LoadOne(IServiceCollection services, DiscoveredPlugin plugin, PluginSettingsConfiguration settings, IConfiguration configuration)
    {
        var manifest = plugin.Manifest!;
        var entryPath = Path.Combine(plugin.Directory, manifest.EntryAssembly!);
        var context = new PluginLoadContext(manifest.Id.ToString(), entryPath);
        var assembly = context.LoadFromAssemblyPath(entryPath);

        var assemblyVersion = assembly.GetName().Version;
        if (assemblyVersion is not null && Version.TryParse(manifest.Version, out var manifestVersion)
            && Normalize(assemblyVersion) != Normalize(manifestVersion))
        {
            plugin.Warnings.Add($"Manifest version {manifestVersion} differs from assembly version {assemblyVersion}.");
        }

        Type[] types;

        try
        {
            types = assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            throw new InvalidOperationException(
                $"Could not scan '{manifest.EntryAssembly}': {ex.LoaderExceptions.FirstOrDefault()?.Message ?? ex.Message}");
        }

        var registered = 0;

        // One context per plugin, shared by its entry point and every extension: a context keeps
        // the record of which warnings it added, so with one each, one part's ClearWarning could
        // take a line another part still holds. Keyed by an object only this load knows.
        var contextKey = new object();
        services.AddKeyedSingleton(contextKey, (serviceProvider, _) => new PluginContext(manifest, plugin,
            serviceProvider.GetRequiredService<Secrets.IPluginSecretStore>(),
            serviceProvider.GetRequiredService<QrCodes.IQrCodeService>(),
            serviceProvider.GetRequiredService<IMessageBroker>(),
            serviceProvider.GetRequiredService<IFlashService>(),
            serviceProvider.GetRequiredService<ILogger<PluginContext>>()));
        PluginContext CreateContext(IServiceProvider serviceProvider) => serviceProvider.GetRequiredKeyedService<PluginContext>(contextKey);

        var concreteTypes = types.Where(t => t.IsClass && !t.IsAbstract).ToList();

        // One singleton per extension type, every interface pointing at the same instance. Per-interface
        // registration would build two, so signing in on one would not sign in the other.
        var extensionTypes = concreteTypes.Where(t => ExtensionInterfaces.Any(i => i.IsAssignableFrom(t))).ToList();

        foreach (var type in extensionTypes)
        {
            var implementationType = type;

            services.AddSingleton(implementationType, serviceProvider => CreateExtension(
                serviceProvider, implementationType, () => CreateContext(serviceProvider)));

            foreach (var extensionInterface in ExtensionInterfaces.Where(i => i.IsAssignableFrom(implementationType)))
                services.AddSingleton(extensionInterface, sp => sp.GetRequiredService(implementationType));

            // The Plugins page reaches a button handler by plugin id; only here are the two known
            // together, so this resolves the shared instance the container already built, not a fresh one.
            if (typeof(IPluginButtonHandler).IsAssignableFrom(implementationType))
                services.AddSingleton(sp => new PluginButtonBinding(
                    manifest.Id.ToString(),
                    (IPluginButtonHandler)sp.GetRequiredService(implementationType)));

            registered++;
        }

        // In interface order, not type-scan order, so the row's capability list reads the same
        // every run.
        foreach (var (extensionInterface, capability) in CapabilityInterfaces)
            if (extensionTypes.Any(t => extensionInterface.IsAssignableFrom(t)))
                plugin.Capabilities.Add(capability);

        settings.SetDefinitions(manifest.Id.ToString(), manifest.Settings);

        RegisterSettings(services, plugin, concreteTypes, assembly, configuration.GetSection(PluginSettingsConfiguration.SectionFor(manifest.Id.ToString())));

        // Optional: a plugin that only exposes providers needs no entry point, and loads as before.
        foreach (var type in concreteTypes.Where(t => typeof(IPlugin).IsAssignableFrom(t)))
        {
            var entryPointType = type;

            services.AddSingleton<LoadedPlugin>(serviceProvider => new LoadedPlugin(
                plugin,
                (IPlugin)ActivatorUtilities.CreateInstance(serviceProvider, entryPointType),
                CreateContext(serviceProvider)));

            registered++;
        }

        if (registered == 0)
            plugin.Warnings.Add("No extension implementations found in the entry assembly.");
    }

    /// <summary>Builds an extension, handing it this plugin's context only when a constructor asks for one.</summary>
    /// <remarks>ActivatorUtilities refuses an argument no constructor takes, and a plugin reading its
    /// settings through options may well need no context at all.</remarks>
    internal static object CreateExtension(IServiceProvider services, Type type, Func<IPluginContext> context)
        => type.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IPluginContext)))
            ? ActivatorUtilities.CreateInstance(services, type, context())
            : ActivatorUtilities.CreateInstance(services, type);

    /// <summary>Binds the settings class a plugin names with <see cref="IPlugin{TSettings}"/>, so its
    /// constructors can take <c>IOptions</c>, <c>IOptionsSnapshot</c> or <c>IOptionsMonitor</c> of it.</summary>
    /// <remarks>A plugin naming a host or shared type would bind its settings over that type for every
    /// plugin, so only a class from its own entry assembly is bound.</remarks>
    internal static void RegisterSettings(
        IServiceCollection services, DiscoveredPlugin plugin, IEnumerable<Type> types, Assembly entryAssembly, IConfiguration section)
    {
        var named = types
            .SelectMany(t => t.GetInterfaces())
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IPlugin<>))
            .Select(i => i.GetGenericArguments()[0])
            .Distinct()
            .ToList();

        if (named.Count == 0) return;

        if (named.Count > 1)
        {
            plugin.Warnings.Add($"Names more than one settings class ({string.Join(", ", named.Select(t => t.Name))}); none is bound.");
            return;
        }

        var settingsType = named[0];

        if (settingsType.Assembly != entryAssembly)
        {
            plugin.Warnings.Add($"Its settings class {settingsType.FullName} is not its own; it is not bound.");
            return;
        }

        services.AddOptions();
        ConfigureMethod.MakeGenericMethod(settingsType).Invoke(null, [services, section]);
    }

    private static readonly MethodInfo ConfigureMethod = typeof(OptionsConfigurationServiceCollectionExtensions)
        .GetMethod(nameof(OptionsConfigurationServiceCollectionExtensions.Configure), [typeof(IServiceCollection), typeof(IConfiguration)])!;

    // "1.0.0" must equal an assembly's 1.0.0.0: Version treats absent components as -1.
    private static Version Normalize(Version version)
        => new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    private static DiscoveredPlugin Errored(string directory, PluginManifest? manifest, string error) => new()
    {
        Directory = directory,
        Manifest = manifest,
        Status = PluginStatus.Errored,
        Error = error,
    };

    private static DiscoveredPlugin Incompatible(string directory, PluginManifest manifest, string reason) => new()
    {
        Directory = directory,
        Manifest = manifest,
        Status = PluginStatus.Incompatible,
        Error = reason,
    };

    /// <summary>What one kind of file a plugin declares for the host to serve (a theme, a sound) may be.</summary>
    /// <param name="Kind">How the warnings name it: "Theme", "Sound".</param>
    /// <param name="NotThisType">The end of the warning for a file of the wrong type.</param>
    /// <param name="MaxSize">The size cap as the warning words it.</param>
    private sealed record DeclaredFileRules(string Kind, Func<string, bool> AllowsExtension, string NotThisType, long MaxBytes, string MaxSize);
}
