using System.Text.Json;
using System.Text.Json.Serialization;

namespace KHost.LocalScreen;

/// <summary>What drives a screen page: which bridge stands where the screen app's preload would.</summary>
public enum ScreenPageDriver
{
    /// <summary>The screen app's own window, talking to the host through its preload bridge.</summary>
    Host = 0,

    /// <summary>The venue editor's preview: the console's postMessage (preview-host.js) stands in for
    /// the host, and nothing the page says goes anywhere.</summary>
    Preview = 1,

    /// <summary>The host's own feed of what the room's screen is sent (host-display.js, reading
    /// <c>/host-display/feed</c>): it listens and never answers.</summary>
    Feed = 2,
}

/// <summary>Which parts of the one screen page are built and wired: every screen (the room's, the
/// venue editor's preview, the host display in Now Playing) is that page with some of these turned off,
/// never a page of its own.</summary>
/// <remarks>
/// <para>Written into the page as <c>window.khostScreenOptions</c> by <see cref="ScreenPage.Build"/> and
/// read once, as the page loads, by <c>screen-ui/screen-options.js</c>; a page without the block is
/// the room's screen. <see cref="Driver"/> stays on this side: it decides which bridge script is
/// inlined, not anything the page itself reads.</para>
/// <para>Add a feature as a property that defaults to the room's behavior, so <see cref="Screen"/>
/// stays everything on.</para>
/// </remarks>
public sealed record ScreenPageOptions
{
    private static readonly JsonSerializerOptions PageJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    /// <summary>The room's screen: everything on, the page as it has always been.</summary>
    public static ScreenPageOptions Screen { get; } = new();

    /// <summary>The venue editor's preview: the room's page, driven by the console with made-up
    /// content. Only the bridge differs, so it can never show a layout the room would not.</summary>
    public static ScreenPageOptions Preview { get; } = new() { Driver = ScreenPageDriver.Preview };

    /// <summary>The host's own copy in Now Playing: the words only for a song with timed lyrics, the
    /// disc drawn from its bytes for a CD+G on the drawn path, otherwise the song's own picture, muted.
    /// Never a sound, never a report, never a screen of the host's; it follows the room's playhead and
    /// rests while it cannot be seen.</summary>
    public static ScreenPageOptions HostDisplay { get; } = new()
    {
        Driver = ScreenPageDriver.Feed,
        Visualizer = false,
        Layout = false,
        IntroCard = false,
        Stills = false,
        Sound = false,
        WindowControls = false,
        Reports = false,
        FollowPlayhead = true,
        RestWhenHidden = true,
    };

    /// <summary>Which bridge drives the page. Not written into the page.</summary>
    [JsonIgnore]
    public ScreenPageDriver Driver { get; init; } = ScreenPageDriver.Host;

    /// <summary>The visualizer under a song's words and the idle look while nothing plays.</summary>
    public bool Visualizer { get; init; } = true;

    /// <summary>The rows around the words: marquee, up next, QR code, logos, song and singer, the lyric bar.</summary>
    public bool Layout { get; init; } = true;

    /// <summary>The card heading a song's words with its title and singer.</summary>
    public bool IntroCard { get; init; } = true;

    /// <summary>The venue's picture, ad stills, the placeholder's stand-ins and the "Up next" card.</summary>
    public bool Stills { get; init; } = true;

    /// <summary>Any sound at all: the song (a stems song mixed in the page), a bed or an ad's sound, the
    /// computer's sound. Off, every element is muted and no audio command is taken.</summary>
    public bool Sound { get; init; } = true;

    /// <summary>The song's own picture decoded from its stream (hls.js).</summary>
    public bool Video { get; init; } = true;

    /// <summary>A CD+G drawn from the disc's bytes (<c>cdg-picture.js</c>) when the load names them.</summary>
    public bool CdgDrawing { get; init; } = true;

    /// <summary>The drawn title bar and edges, double-click and Escape for full screen.</summary>
    public bool WindowControls { get; init; } = true;

    /// <summary>Playback reports, a song's end, errors and "ready" back to whatever drives the page.</summary>
    public bool Reports { get; init; } = true;

    /// <summary>The song's clock follows the room screen's reported playhead rather than an element of
    /// its own (<c>host-display.js</c>). Needs the <see cref="ScreenPageDriver.Feed"/> driver.</summary>
    public bool FollowPlayhead { get; init; }

    /// <summary>No drawing and no decoding while the page cannot be seen (window hidden or minimized,
    /// the frame off screen); back at the playhead on return. Needs the <see cref="ScreenPageDriver.Feed"/> driver.</summary>
    public bool RestWhenHidden { get; init; }

    /// <summary>The block <see cref="ScreenPage.Build"/> writes into the page.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, PageJson);

    /// <summary>Refuses a combination the page cannot honor, so it fails at build rather than in the room.</summary>
    internal void Validate()
    {
        if ((FollowPlayhead || RestWhenHidden) && Driver != ScreenPageDriver.Feed)
            throw new InvalidOperationException("Following the playhead and resting while hidden come from the host display's feed (ScreenPageDriver.Feed).");

        if (FollowPlayhead && Sound)
            throw new InvalidOperationException("A page following another's playhead must never play a sound of its own.");

        if (Driver == ScreenPageDriver.Feed && Reports)
            throw new InvalidOperationException("The host display's feed only listens: turn Reports off.");
    }
}
