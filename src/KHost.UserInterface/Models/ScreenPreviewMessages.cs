using System.Text.Json;
using System.Text.Json.Nodes;
using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.Common.Lyrics;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.IPC.SignalR.Contracts;

namespace KHost.UserInterface.Models;

/// <summary>What the venue dialog's preview sends the screen page: the page messages the screen
/// would get (theme, layout, every component's content, a song's words and the next-singer card),
/// built from the dialog's unsaved model and made-up names, songs and words.</summary>
/// <remarks>Spelled as the screen app spells its own messages (camelCase, enums as the page's
/// kebab-case words, component and moment keys from <see cref="ScreenComponents"/>), so the preview
/// page reads them with the same handlers as the screen.</remarks>
public static class ScreenPreviewMessages
{
    /// <summary>The song the preview sings: made up, like its words.</summary>
    internal const string SampleTitle = "Neon Harbour";
    internal const string SampleArtist = "The Static Hours";
    internal const string SampleSinger = "Jess";

    /// <summary>The words the preview sings, as their own timing: two pages, two voices.</summary>
    internal static readonly TimedLyrics SampleWords = BuildSampleWords();

    /// <summary>Who is up next in the preview, and with what.</summary>
    internal static readonly IReadOnlyList<(string Singer, string Song, string Artist)> SampleQueue =
    [
        ("Marco", "Paper Comets", "Lila Reyes"),
        ("Priya", "Glass Elevator", "The Overpass"),
        ("Dee", "Midnight Laundromat", "Sunday Static"),
    ];

    // A made-up code: three finder squares and seeded noise, so it reads as a code and links nowhere.
    private const int SampleQrModules = 21;

    // As the screen app writes its messages.
    private static readonly JsonSerializerOptions PageJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly string SampleQrCodeUrl = BuildSampleQrCodeUrl(7);

    /// <summary>Every message, in the order the page should take them.</summary>
    /// <param name="model">The dialog's model, unsaved edits included.</param>
    /// <param name="logoUrl">Where the venue's logo is served from, or null for none.</param>
    public static IReadOnlyList<JsonObject> Build(EditVenueModel model, string? logoUrl = null)
    {
        var settings = SettingsOf(model);

        return
        [
            Theme(settings),
            Layout(model),
            .. ScreenComponents.All.Select(c => Component(c.Key, ContentOf(c.Item, model, settings, logoUrl))),
            TimedLyrics(model),
            NextSinger(model),
        ];
    }

    /// <summary>The page's key for a message: messages with the same key replace each other.</summary>
    public static string KeyOf(JsonObject message)
        => $"{(string?)message["type"]}:{(string?)message["key"]}";

    /// <summary>Where everything goes, in the page's words.</summary>
    public static JsonObject Layout(EditVenueModel model)
    {
        var layout = ScreenLayouts.Normalise(model.Layout);
        var items = new JsonArray();
        foreach (var entry in layout.Items)
        {
            items.Add(new JsonObject
            {
                ["key"] = ScreenComponents.Info(entry.Item).Key,
                ["row"] = RowWord(entry.Slot),
                ["order"] = entry.Order,
                ["size"] = SizeWord(entry.Size),
                ["moments"] = new JsonArray([.. ScreenComponents.Moments
                    .Where(m => (entry.Moments & m.Moment) != 0)
                    .Select(m => (JsonNode?)JsonValue.Create(m.Key))]),
            });
        }

        return new JsonObject
        {
            ["type"] = "screen-layout",
            ["items"] = items,
            ["topGap"] = layout.TopGap,
            ["bottomGap"] = layout.BottomGap,
            ["edgeMargins"] = new JsonObject
            {
                ["top"] = model.Layout.MarginTop ?? 0,
                ["bottom"] = model.Layout.MarginBottom ?? 0,
                ["left"] = model.Layout.MarginLeft ?? 0,
                ["right"] = model.Layout.MarginRight ?? 0,
            },
        };
    }

    /// <summary>Why a placed component shows nothing in the preview (and so on the screen), or null
    /// when it shows something.</summary>
    public static string? NothingShownReason(ScreenItem item, EditVenueModel model) => item switch
    {
        ScreenItem.GuestQrCode when string.IsNullOrWhiteSpace(model.QrCodeSource) => "No code chosen under Screen QR codes",
        ScreenItem.LyricProgress when model.LyricProgress == LyricProgress.Off => "Off under Lyric progress",
        ScreenItem.VenueLogo when model.BrandingImageMediaId is null => "No branding image chosen",
        _ => null,
    };

    /// <summary>A row in the page's words.</summary>
    public static string RowWord(ScreenSlot slot) => slot switch
    {
        ScreenSlot.Top => "top",
        ScreenSlot.Bottom => "bottom",
        _ => "off",
    };

    /// <summary>A row from the page's words; null for anything else.</summary>
    public static ScreenSlot? RowFromWord(string? word) => word switch
    {
        "top" => ScreenSlot.Top,
        "bottom" => ScreenSlot.Bottom,
        "off" => ScreenSlot.Off,
        _ => null,
    };

    /// <summary>A size step in the page's words.</summary>
    public static string SizeWord(ScreenItemSize size) => size switch
    {
        ScreenItemSize.Small => "small",
        ScreenItemSize.Large => "large",
        ScreenItemSize.ExtraLarge => "extra-large",
        _ => "medium",
    };

    /// <summary>A moment's key, as the page names it.</summary>
    public static string MomentKey(ScreenMoments moment)
        => ScreenComponents.Moments.First(m => m.Moment == moment).Key;

    private static Venue.VenueSettings SettingsOf(EditVenueModel model)
    {
        // What Save would write, so the preview resolves colours the one way every display does.
        var venue = new Venue { Name = model.Name };
        model.ApplyTo(venue);
        return venue.Settings;
    }

    private static JsonObject Theme(Venue.VenueSettings settings)
    {
        var colours = settings.ResolveScreenColours();
        var card = NextSingerCardLook.Resolve(settings);
        return new JsonObject
        {
            ["type"] = "screen-theme",
            ["background"] = colours.Background,
            ["lyricsSung"] = colours.LyricsSung,
            ["lyricsUnsung"] = colours.LyricsUnsung,
            ["lyricsOutline"] = colours.LyricsOutline,
            ["introText"] = colours.IntroText,
            ["introOutline"] = colours.IntroOutline,
            ["nextSingerText"] = colours.NextSingerText,
            ["nextSingerName"] = colours.NextSingerName,
            ["nextSingerPanel"] = colours.NextSingerPanel,
            ["nextSingerPanelEdgeColour"] = colours.NextSingerPanelEdge,
            ["nextSingerWordEdgeColour"] = colours.NextSingerWordEdge,
            ["nextSingerPanelOpacity"] = card.PanelOpacity,
            ["nextSingerPanelBlur"] = card.PanelBlur,
            ["nextSingerPanelEdge"] = card.PanelEdge,
            ["nextSingerWordEdge"] = card.WordEdge,
            ["nextSingerFullStrengthLines"] = card.FullStrengthLines,
            ["nextSingerNameSize"] = card.NameSize,
            ["breakMusicCardText"] = colours.BreakMusicCardText,
            ["breakMusicCardBackground"] = colours.BreakMusicCardBackground,
            ["qrCodeFrame"] = colours.QrCodeFrame,
            ["qrCodeCaption"] = colours.QrCodeCaption,
        };
    }

    private static JsonObject Component(string key, JsonObject? content) => new()
    {
        ["type"] = "screen-component",
        ["key"] = key,
        ["content"] = content,
    };

    /// <summary>One component's made-up content, shaped as its <see cref="ScreenComponentContent"/>;
    /// null where the screen would show nothing.</summary>
    private static JsonObject? ContentOf(ScreenItem item, EditVenueModel model, Venue.VenueSettings settings, string? logoUrl)
    {
        if (NothingShownReason(item, model) is not null) return null;

        var (nextSinger, nextSong, _) = SampleQueue[0];
        ScreenComponentContent? content = item switch
        {
            ScreenItem.Marquee => Marquee(settings),
            ScreenItem.GuestQrCode => new QrCodeContent
            {
                ImageUrl = SampleQrCodeUrl,
                Caption = "Request a song",
                Modules = SampleQrModules,
                SafeZone = model.QrCodeSafeZone > 0 ? model.QrCodeSafeZone : 1,
            },
            ScreenItem.SongTitle => new SongTitleContent { Title = SampleTitle, Artist = SampleArtist },
            ScreenItem.SingerName => new SingerNameContent { Name = SampleSinger },
            ScreenItem.UpNext => new UpNextContent { Singer = nextSinger, Song = nextSong },
            ScreenItem.BreakMusicCard => new BreakMusicCardContent { Title = "Slow Signal", Artist = "Harbour Lights" },
            ScreenItem.VenueLogo when logoUrl is not null => new VenueLogoContent { ImageUrl = logoUrl },
            // The lyric bar draws from the words (timed-lyrics' progress), never from content.
            _ => null,
        };

        if (content is null) return null;

        // The marquee's segment kinds are words on the page, as the screen app sends them.
        var node = JsonSerializer.SerializeToNode(content, content.GetType(), PageJson)!.AsObject();
        if (content is MarqueeContent marquee)
            node["entries"] = new JsonArray([.. marquee.Entries.Select(e => (JsonNode?)new JsonObject
            {
                ["text"] = e.Text,
                ["kind"] = e.Kind.ToString().ToLowerInvariant(),
            })]);
        return node;
    }

    private static MarqueeContent Marquee(Venue.VenueSettings settings)
    {
        var colours = settings.ResolveScreenColours();
        var glyph = MarqueeEntrySegmenter.ResolveGlyph(settings.MarqueeDividerShape);

        var entries = new List<MarqueeSegment>();
        // Worded as the screen's marquee source words it: the venue's count and entry format.
        foreach (var (index, (singer, song, artist)) in SampleQueue.Take(settings.MarqueeSingerCount).Index())
        {
            if (index > 0 && glyph is not null)
                entries.Add(new MarqueeSegment { Text = "", Kind = MarqueeSegmentKind.Separator });
            var entry = new UpNextEntry { Position = index + 1, Singer = singer, Title = song, Artist = artist };
            entries.AddRange(MarqueeEntrySegmenter.ComposeSegments(entry, settings.MarqueeEntryFormat));
        }

        return new MarqueeContent
        {
            Entries = entries,
            // The made-up queue has one song per singer.
            Message = MarqueeText.ComposeMessage(settings.MarqueeMessage, SampleQueue.Count, SampleQueue.Count),
            BackgroundColor = colours.MarqueeBackground,
            TextColor = colours.MarqueeText,
            SingerColor = colours.MarqueeSinger,
            SongColor = colours.MarqueeSong,
            DividerColor = colours.MarqueeDivider,
            DividerGlyph = glyph,
            BackgroundOpacityPercent = settings.MarqueeBackgroundOpacity,
            FontSizePixels = settings.MarqueeFontSizePixels,
            ScrollSpeed = settings.MarqueeScrollSpeed,
            PinLabel = settings.MarqueePinLabel,
        };
    }

    /// <summary>A song's words, with the venue's lyric progress worked out from them as the host
    /// does, so the lyric bar has something to draw.</summary>
    private static JsonObject TimedLyrics(EditVenueModel model)
    {
        var words = SampleWords;
        JsonObject? progress = null;
        if (model.LyricProgress != LyricProgress.Off && LyricLanes.SungSpansAsOneLane(words) is { } sung)
        {
            progress = new JsonObject
            {
                ["mode"] = model.LyricProgress.ToString().ToLowerInvariant(),
                ["lastWordSeconds"] = sung.Spans[^1].EndSeconds,
                ["durationSeconds"] = words.DurationSeconds,
                ["lanes"] = model.LyricProgress == LyricProgress.Bars
                    ? new JsonArray([.. LyricLanes.SungSpansByVoice(words).Select(lane => (JsonNode?)new JsonObject
                    {
                        ["color"] = lane.Color is { } c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : null,
                        ["spans"] = new JsonArray([.. lane.Spans.Select(s => (JsonNode?)new JsonObject
                        {
                            ["start"] = s.StartSeconds,
                            ["end"] = s.EndSeconds,
                        })]),
                    })])
                    : new JsonArray(),
            };
        }

        return new JsonObject
        {
            ["type"] = "timed-lyrics",
            ["lyrics"] = JsonSerializer.SerializeToNode(words, PageJson),
            ["intro"] = new JsonObject { ["title"] = SampleTitle, ["artist"] = SampleArtist, ["singer"] = SampleSinger },
            ["leadInSeconds"] = 0,
            ["replacing"] = false,
            ["progress"] = progress,
        };
    }

    /// <summary>The card the screen shows between singers.</summary>
    private static JsonObject NextSinger(EditVenueModel model)
    {
        var (singer, song, artist) = SampleQueue[0];
        return new JsonObject
        {
            ["type"] = "next-singer",
            ["singer"] = singer,
            ["song"] = song,
            ["artist"] = artist,
            ["background"] = model.NextSingerBackground.ToString().ToLowerInvariant(),
            ["visualiser"] = null,
        };
    }

    /// <summary>Made-up words in two voices: an intro to 6s, two pages of singing, an outro to 44s.</summary>
    private static TimedLyrics BuildSampleWords()
    {
        static LyricLine Line(double start, double y, params string[] words)
        {
            var syllables = new List<LyricSyllable>();
            var t = start;
            foreach (var (i, word) in words.Index())
            {
                syllables.Add(new LyricSyllable(t, t + 0.55, i < words.Length - 1 ? word + " " : word));
                t += 0.6;
            }
            return new LyricLine { Position = new LyricBox(40, y, 560, 48), Syllables = syllables };
        }

        return new TimedLyrics
        {
            DurationSeconds = 44,
            Bounds = new LyricBox(0, 0, 640, 360),
            Pages =
            [
                new LyricPage
                {
                    ShowFromSeconds = 4, ShowUntilSeconds = 19, Voice = "1",
                    Lines =
                    [
                        Line(6, 130, "Paper", "lanterns", "drifting", "down", "the", "river"),
                        Line(11, 190, "every", "window", "humming", "in", "the", "blue"),
                    ],
                },
                new LyricPage
                {
                    ShowFromSeconds = 19, ShowUntilSeconds = 34, Voice = "2",
                    Lines =
                    [
                        Line(20, 130, "Tin", "can", "comets", "over", "Harbour", "Lane"),
                        Line(25, 190, "we", "keep", "the", "porch", "light", "on", "for", "you"),
                    ],
                },
            ],
        };
    }

    private static string BuildSampleQrCodeUrl(int seed)
    {
        long state = seed;
        double Next() => (state = (state * 1103515245 + 12345) % 2147483648) / 2147483648.0;
        static bool InFinder(int x, int y) => (x < 8 && y < 8) || (x > 12 && y < 8) || (x < 8 && y > 12);

        var svg = new System.Text.StringBuilder(
            "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 21 21' shape-rendering='crispEdges'><rect width='21' height='21' fill='#fff'/>");
        for (var y = 0; y < SampleQrModules; y++)
            for (var x = 0; x < SampleQrModules; x++)
                if (!InFinder(x, y) && Next() > 0.52)
                    svg.Append($"<rect x='{x}' y='{y}' width='1' height='1'/>");

        foreach (var (fx, fy) in new[] { (0, 0), (14, 0), (0, 14) })
            svg.Append($"<rect x='{fx}' y='{fy}' width='7' height='7'/>")
               .Append($"<rect x='{fx + 1}' y='{fy + 1}' width='5' height='5' fill='#fff'/>")
               .Append($"<rect x='{fx + 2}' y='{fy + 2}' width='3' height='3'/>");

        return "data:image/svg+xml," + Uri.EscapeDataString(svg.Append("</svg>").ToString());
    }
}
