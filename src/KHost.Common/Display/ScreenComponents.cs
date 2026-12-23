using KHost.Abstractions.Models;

namespace KHost.Common.Display;

/// <summary>How a component sits in its row.</summary>
public enum ScreenComponentKind
{
    /// <summary>Full width: stretches across what its row leaves, and stacks with the row's other bands.</summary>
    Band,

    /// <summary>A fixed-size block, as wide as its content at its size step.</summary>
    Badge,
}

/// <summary>Everything the editor, the layout rules and the screen need to know about one component,
/// in one place. Adding a component starts here.</summary>
/// <param name="Item">The component.</param>
/// <param name="Key">Its name on the wire and in the screen page (kebab-case, stable).</param>
/// <param name="Name">What the host sees it called.</param>
/// <param name="Description">One line for the editor's hover text: what it shows.</param>
/// <param name="Kind">Band or badge.</param>
/// <param name="Moments">The moments it has anything to show at; ticking any other does nothing.</param>
/// <param name="HasSize">Whether the layout sizes it (the marquee has its own text size).</param>
/// <param name="NothingThen">Why it has nothing to show at a moment outside <paramref name="Moments"/>,
/// for the editor's hover text on that cell.</param>
public sealed record ScreenComponentInfo(
    ScreenItem Item,
    string Key,
    string Name,
    string Description,
    ScreenComponentKind Kind,
    ScreenMoments Moments,
    bool HasSize,
    string? NothingThen = null)
{
    /// <summary>Whether this component stretches and stacks.</summary>
    public bool IsBand => Kind == ScreenComponentKind.Band;
}

/// <summary>The components the screen can place, described once.</summary>
public static class ScreenComponents
{
    /// <summary>Every component, in the order the editor lists them.</summary>
    public static IReadOnlyList<ScreenComponentInfo> All { get; } =
    [
        new(ScreenItem.Marquee, "marquee", "Marquee",
            "The scrolling band naming who is up next, with the venue's message.",
            ScreenComponentKind.Band, ScreenMoments.All, HasSize: false),
        new(ScreenItem.LyricProgress, "lyric-progress", "Lyric bar",
            "Where the words are in the song: the bars, or the outro box, as the Lyric progress setting draws it.",
            ScreenComponentKind.Band, ScreenMoments.Singing, HasSize: true,
            NothingThen: "The lyric bar belongs to a song, so there is nothing to show outside one."),
        new(ScreenItem.GuestQrCode, "guest-qr-code", "Guest QR code",
            "The code guests scan, from the source chosen in the QR codes section.",
            ScreenComponentKind.Badge, ScreenMoments.All, HasSize: true),
        new(ScreenItem.SongTitle, "song-title", "Song & artist",
            "The song being sung and its artist. Kept out of sight, its room held, while the intro card names the song.",
            ScreenComponentKind.Badge, ScreenMoments.Singing, HasSize: true,
            NothingThen: "There is no song between singers."),
        new(ScreenItem.SingerName, "singer-name", "Singer's name",
            "Who is on the mic.",
            ScreenComponentKind.Badge, ScreenMoments.Singing, HasSize: true,
            NothingThen: "Nobody is on the mic then."),
        new(ScreenItem.UpNext, "up-next", "Up next",
            "The next singer and their song. Kept out of sight while the next-singer card names them full size.",
            ScreenComponentKind.Badge, ScreenMoments.All, HasSize: true),
        new(ScreenItem.BreakMusicCard, "break-music-card", "Break music card",
            "What the break music is playing; shown only while it plays.",
            ScreenComponentKind.Badge, ScreenMoments.BetweenSingers, HasSize: true,
            NothingThen: "Break music never plays during a song."),
        new(ScreenItem.VenueLogo, "venue-logo", "Venue logo",
            "The venue's logo, small.",
            ScreenComponentKind.Badge, ScreenMoments.All, HasSize: true),
        new(ScreenItem.HostLogo, "host-logo", "Host logo",
            "The host's logo, small.",
            ScreenComponentKind.Badge, ScreenMoments.All, HasSize: true),
    ];

    private static readonly Dictionary<ScreenItem, ScreenComponentInfo> ByItem = All.ToDictionary(c => c.Item);
    private static readonly Dictionary<string, ScreenComponentInfo> ByKey = All.ToDictionary(c => c.Key);

    /// <summary>The description of one component.</summary>
    public static ScreenComponentInfo Info(ScreenItem item) => ByItem[item];

    /// <summary>The component with this wire key, or null.</summary>
    public static ScreenComponentInfo? FromKey(string key) => ByKey.GetValueOrDefault(key);

    /// <summary>Every moment, in the order of a night, with its wire key, name and what it covers.</summary>
    public static IReadOnlyList<ScreenMomentInfo> Moments { get; } =
    [
        new(ScreenMoments.BetweenSingers, "between", "Between singers", "Whenever no song plays: the next-singer card, break music, an ad, the idle picture."),
        new(ScreenMoments.Singing, "singing", "Singing", "While a song plays, from its intro to its last note."),
    ];
}

/// <summary>One moment of the night as the editor and the wire name it.</summary>
public sealed record ScreenMomentInfo(ScreenMoments Moment, string Key, string Name, string Description);
