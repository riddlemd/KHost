namespace KHost.LocalScreen;

/// <summary>Who the screen page is built for.</summary>
public enum ScreenPageMode
{
    /// <summary>The screen app's own window, talking to the host through its preload bridge.</summary>
    Screen = 0,

    /// <summary>The venue editor's preview: the same page in an iframe, driven by the console's
    /// postMessage instead of a host (preview-host.js), with no video behind the words.</summary>
    Preview = 1,
}

/// <summary>The screen page, with every script inlined from the embedded resources.</summary>
/// <remarks>One builder for the screen and the console's preview, so the preview can never show a
/// layout the screen would not.</remarks>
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
        "player.js",
    ];

    /// <summary>Where index.html leaves room for the preview's script, before player.js reads the bridge.</summary>
    internal const string PreviewHostMarker = "<!-- preview-host.js: inlined here only in a preview (ScreenPage.Build). -->";

    /// <summary>Builds the page for <paramref name="mode"/>.</summary>
    public static string Build(ScreenPageMode mode)
    {
        var html = ReadResource("screen-ui/index.html");

        foreach (var script in Scripts)
            html = Inline(html, script);

        if (!html.Contains(PreviewHostMarker, StringComparison.Ordinal))
            throw new InvalidOperationException("index.html no longer marks where the preview's script goes.");

        // A screen has a host: the preview's stand-in bridge would replace the real one.
        return html.Replace(
            PreviewHostMarker,
            mode == ScreenPageMode.Preview ? ScriptOf("preview-host.js") : string.Empty,
            StringComparison.Ordinal);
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

    private static string ScriptOf(string fileName) => $"<script>{ReadResource($"screen-ui/{fileName}")}</script>";
}
