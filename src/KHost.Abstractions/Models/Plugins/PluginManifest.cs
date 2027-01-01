namespace KHost.Abstractions.Models.Plugins;

/// <summary>A plugin's own declaration of itself: identity, entry point, and what it offers the
/// host. Ships as <c>manifest.json</c> beside the plugin's assemblies.</summary>
public class PluginManifest
{
    /// <summary>The plugin's own identity. Stays the same across every version the plugin ever
    /// publishes; a catalog release and an installed row are recognized as one plugin by this id.</summary>
    public required Guid Id { get; set; }

    /// <summary>Shown throughout the host — the Plugins page, install progress, table dialogs.</summary>
    public required string Name { get; set; }

    /// <summary>The plugin's own version string; shown to the host and otherwise not interpreted.</summary>
    public required string Version { get; set; }

    /// <summary>Publisher's name, shown on the Plugins page. Null when the publisher gave none.</summary>
    public string? Author { get; set; }

    /// <summary>Publisher's description, shown on the Plugins page. Null when the publisher gave
    /// none.</summary>
    public string? Description { get; set; }

    /// <summary>The plugin's website, an absolute http(s) URL, linked from the Plugins page. Null when
    /// the publisher gave none.</summary>
    /// <remarks>Added in contracts 1.3.0; an older host ignores it.</remarks>
    public string? Homepage { get; set; }

    /// <summary>Where the plugin's source lives, an absolute http(s) URL, linked from the Plugins page.</summary>
    /// <remarks>Added in contracts 1.3.0; an older host ignores it.</remarks>
    public string? Repository { get; set; }

    /// <summary>The plugin's license as an SPDX identifier (<c>MIT</c>, <c>GPL-3.0-only</c>) or a short
    /// name, shown on the Plugins page.</summary>
    /// <remarks>Added in contracts 1.3.0; an older host ignores it.</remarks>
    public string? License { get; set; }

    /// <summary>Where to get help or report a problem, an absolute http(s) URL, linked from the
    /// Plugins page.</summary>
    /// <remarks>Added in contracts 1.3.0; an older host ignores it.</remarks>
    public string? Support { get; set; }

    /// <summary>Path to the plugin's entry point assembly, relative to this manifest's own folder.</summary>
    /// <remarks>Null or blank for a plugin that only ships content, such as <see cref="Themes"/> (contracts
    /// 1.2.0), <see cref="Sounds"/> (contracts 1.4.0) or <see cref="Pages"/> (contracts 1.8.0): it has no code
    /// to load.</remarks>
    public string? EntryAssembly { get; set; }

    // MIGRATION: manifest apiVersion (plugin API 8 = contracts 0.61) -> the contracts read from .deps.json; remove at contracts 2.0
    /// <summary>The legacy plugin API number, read only from a manifest built before contracts 1.0
    /// and only when the plugin's <c>.deps.json</c> names no <c>KHost.Abstractions</c>. A new
    /// plugin omits it: the contracts it needs are read from what it was compiled against.</summary>
    public int? ApiVersion { get; set; }

    /// <summary>A Bootstrap Icons glyph, or <see cref="PluginIcon.ImageSpecifier"/> for its image.</summary>
    public string? Icon { get; set; }

    /// <summary>Settings the host prompts for on the Plugins page and hands back as the options of the
    /// class the plugin names with <see cref="Services.IPlugin{TSettings}"/>.</summary>
    public List<PluginSettingDefinition> Settings { get; set; } = [];

    /// <summary>Buttons the host draws, run through <see cref="Services.IPluginButtonHandler"/>.</summary>
    public List<PluginButtonDefinition> Buttons { get; set; } = [];

    /// <summary>Extra extensions the folder scan recognizes; it asserts, it does not convert.</summary>
    public List<string> ImportFormats { get; set; } = [];

    /// <summary>Lists this plugin as a QR code source; nothing draws until the venue picks it.</summary>
    public PluginQrCodeDefinition? QrCode { get; set; }

    /// <summary>Console themes this plugin ships: stylesheets the host offers beside its built-ins and
    /// serves as written, while the plugin is loaded.</summary>
    public List<PluginThemeDefinition> Themes { get; set; } = [];

    /// <summary>Sound Board clips this plugin ships: audio files the host offers in the pad editor and
    /// serves from the plugin's folder, while the plugin is loaded.</summary>
    /// <remarks>Added in contracts 1.4.0; a plugin that ships only sounds needs it.</remarks>
    public List<PluginSoundDefinition> Sounds { get; set; } = [];

    /// <summary>Pages this plugin ships: folders of HTML the host serves and opens in a dialog from the
    /// plugin's row on the Plugins page, answered through <see cref="Services.IPluginPageHandler"/>.</summary>
    /// <remarks>Added in contracts 1.8.0; an older host ignores it.</remarks>
    public List<PluginPageDefinition> Pages { get; set; } = [];
}
