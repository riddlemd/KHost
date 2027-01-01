namespace KHost.LocalScreen;

/// <summary>The screen page, with every script inlined from the embedded resources.</summary>
/// <remarks>One builder for the screen, the console's preview and the host display, so none of them
/// can show what the room's screen would not draw; what each leaves out is its
/// <see cref="ScreenPageOptions"/>.</remarks>
public static class ScreenPage
{
    /// <summary>Every script the page loads, each swapped for its source where index.html's tag sits.</summary>
    /// <remarks>Order here is immaterial: the page's own tag order decides what is defined first.</remarks>
    private static readonly string[] Scripts =
    [
        // The console's own module: one list of browser keys canceled, for every KHost window.
        "browser-keys.js",
        // hls.js before player.js, which reads Hls at load time to pick its playback path.
        "hls.light.min.js",
        "title-bar.js",
        "lyrics-overlay.js",
        "intro-card.js",
        "screen-components.js",
        "components/marquee.js",
        "lyric-progress.js",
        "components/guest-qr-code.js",
        "components/song-title.js",
        "components/singer-name.js",
        "components/up-next.js",
        "components/break-music-card.js",
        "components/venue-logo.js",
        "components/host-logo.js",
        "screen-layout.js",
        "lead-in.js",
        "stem-mixer.js",
        "wake-watch.js",
        "butterchurn.min.js",
        "visualizer-presets.js",
        "eq-visualizers.js",
        "visualizer.js",
        "cdg-picture.js",
        "system-audio.js",
        "screen-chrome.js",
        "screen-options.js",
        "player.js",
    ];

    /// <summary>Where index.html leaves room for the preview's script, before player.js reads the bridge.</summary>
    internal const string PreviewHostMarker = "<!-- preview-host.js: inlined here only in a preview (ScreenPage.Build). -->";

    /// <summary>Where index.html leaves room for the host display's script, beside the preview's.</summary>
    internal const string HostDisplayMarker = "<!-- host-display.js: inlined here only in the host display (ScreenPage.Build). -->";

    /// <summary>Where index.html leaves room for the page's options, ahead of every script that reads them.</summary>
    internal const string OptionsMarker = "<!-- screen options: written here by ScreenPage.Build. -->";

    /// <summary>The MilkDrop engine: the largest script by far, and drawn only by the visualizer.</summary>
    private const string VisualizerEngine = "butterchurn.min.js";

    /// <summary>Builds the page with <paramref name="options"/>' parts.</summary>
    public static string Build(ScreenPageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var html = ReadResource("screen-ui/index.html");

        foreach (var script in Scripts)
        {
            // A page without the visualizer never builds the engine, so it does not carry it either.
            html = !options.Visualizer && script == VisualizerEngine
                ? Without(html, script)
                : Inline(html, script);
        }

        html = Fill(html, OptionsMarker, $"<script>window.khostScreenOptions = {options.ToJson()};</script>");

        // A screen has a host: a stand-in bridge would replace the real one.
        html = Fill(html, PreviewHostMarker, options.Driver == ScreenPageDriver.Preview ? ScriptOf("preview-host.js") : string.Empty);
        return Fill(html, HostDisplayMarker, options.Driver == ScreenPageDriver.Feed ? ScriptOf("host-display.js") : string.Empty);
    }

    /// <summary>Puts <paramref name="content"/> where index.html marks it; a mark gone throws, rather than
    /// building a page missing its bridge or its options.</summary>
    private static string Fill(string html, string marker, string content)
    {
        if (!html.Contains(marker, StringComparison.Ordinal))
            throw new InvalidOperationException($"index.html no longer holds the mark '{marker}'.");

        return html.Replace(marker, content, StringComparison.Ordinal);
    }

    /// <summary>An embedded resource's text, by its LogicalName.</summary>
    internal static string ReadResource(string name)
    {
        using var stream = typeof(ScreenPage).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource '{name}' is missing.");

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Replaces a script tag with the script itself.</summary>
    /// <remarks>A renamed tag in index.html then throws, instead of showing a silent black window.</remarks>
    private static string Inline(string html, string fileName)
    {
        var scriptTag = $"<script src=\"{fileName}\"></script>";
        if (!html.Contains(scriptTag, StringComparison.Ordinal))
            throw new InvalidOperationException($"index.html no longer contains {scriptTag} for {fileName} to be inlined into.");

        return html.Replace(scriptTag, ScriptOf(fileName), StringComparison.Ordinal);
    }

    /// <summary>Drops a script tag the options leave out, still throwing when the tag itself is gone.</summary>
    private static string Without(string html, string fileName)
    {
        var scriptTag = $"<script src=\"{fileName}\"></script>";
        if (!html.Contains(scriptTag, StringComparison.Ordinal))
            throw new InvalidOperationException($"index.html no longer contains {scriptTag}.");

        return html.Replace(scriptTag, string.Empty, StringComparison.Ordinal);
    }

    private static string ScriptOf(string fileName) => $"<script>{ReadResource($"screen-ui/{fileName}")}</script>";
}
