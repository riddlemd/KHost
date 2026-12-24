using System.Text.Json.Nodes;
using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>What the venue dialog's preview sends the screen page: the page's own messages, spelled
/// as the screen app spells them, from the dialog's model and made-up content.</summary>
public class ScreenPreviewMessagesTests
{
    [Fact]
    public void Build_SendsTheThemeLayoutEveryComponentTheWordsAndTheNextSinger_InThatOrder()
    {
        var messages = ScreenPreviewMessages.Build(Model());

        Assert.Equal(
            ["screen-theme", "screen-layout", .. ScreenComponents.All.Select(_ => "screen-component"), "timed-lyrics", "next-singer"],
            messages.Select(m => (string?)m["type"]));
        Assert.Equal(
            ScreenComponents.All.Select(c => c.Key),
            messages.Where(m => (string?)m["type"] == "screen-component").Select(m => (string?)m["key"]));
    }

    /// <summary>The preview replaces a message by its key; a component's is its own.</summary>
    [Fact]
    public void KeyOf_TellsComponentsApart()
    {
        var keys = ScreenPreviewMessages.Build(Model()).Select(ScreenPreviewMessages.KeyOf).ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Contains("screen-component:guest-qr-code", keys);
        Assert.Contains("screen-layout:", keys);
    }

    [Fact]
    public void Layout_SaysEachComponentsRowOrderSizeAndMoments_InThePagesWords()
    {
        var model = Model();
        model.Layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items =
            [
                new() { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Order = 0, Size = ScreenItemSize.ExtraLarge, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Top, Order = 1, Size = ScreenItemSize.Small, Moments = ScreenMoments.BetweenSingers },
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Bottom, Order = 0, Moments = ScreenMoments.All },
            ],
            TopGap = 1,
            BottomGap = 1,
            MarginTop = 0.5,
            MarginBottom = 5.1,
            MarginLeft = 1,
            MarginRight = 2.5,
        });

        var layout = ScreenPreviewMessages.Layout(model);

        Assert.Equal("screen-layout", (string?)layout["type"]);
        // The bottom row holds only a band: nothing sits on its left, so its split is at 0.
        Assert.Equal((1, 0), ((int)layout["topGap"]!, (int)layout["bottomGap"]!));
        var margins = layout["edgeMargins"]!;
        Assert.Equal((0.5, 5.1, 1.0, 2.5), ((double)margins["top"]!, (double)margins["bottom"]!, (double)margins["left"]!, (double)margins["right"]!));

        var items = layout["items"]!.AsArray().Select(i => i!.AsObject()).ToDictionary(i => (string)i["key"]!);
        Assert.Equal(ScreenComponents.All.Select(c => c.Key).Order(), items.Keys.Order());

        var singer = items["singer-name"];
        Assert.Equal(("top", 0, "extra-large"), ((string?)singer["row"], (int)singer["order"]!, (string?)singer["size"]));
        Assert.Equal(["singing"], singer["moments"]!.AsArray().Select(m => (string?)m));

        var code = items["guest-qr-code"];
        Assert.Equal(("top", 1, "small"), ((string?)code["row"], (int)code["order"]!, (string?)code["size"]));
        Assert.Equal(["between"], code["moments"]!.AsArray().Select(m => (string?)m));

        Assert.Equal(("bottom", 0), ((string?)items["marquee"]["row"], (int)items["marquee"]["order"]!));
        Assert.Equal("off", (string?)items["venue-logo"]["row"]);
        Assert.Equal("off", (string?)items["host-logo"]["row"]);
    }

    [Fact]
    public void TheComponents_CarryMadeUpContent_ShapedAsTheirScreenContent()
    {
        var model = Model();
        model.QrCodeSource = "any";
        model.QrCodeSafeZone = 3;
        model.VenueLogoMediaId = Guid.NewGuid();
        model.HostLogoMediaId = Guid.NewGuid();

        var content = Contents(ScreenPreviewMessages.Build(model, venueLogoUrl: "/media/image/logo", hostLogoUrl: "/media/image/kj"));

        Assert.Equal(
            (ScreenPreviewMessages.SampleTitle, ScreenPreviewMessages.SampleArtist),
            ((string?)content["song-title"]!["title"], (string?)content["song-title"]!["artist"]));
        Assert.Equal(ScreenPreviewMessages.SampleSinger, (string?)content["singer-name"]!["name"]);
        Assert.Equal(ScreenPreviewMessages.SampleQueue[0].Singer, (string?)content["up-next"]!["singer"]);
        Assert.Equal(ScreenPreviewMessages.SampleQueue[0].Song, (string?)content["up-next"]!["song"]);
        Assert.NotNull((string?)content["break-music-card"]!["title"]);
        Assert.Equal("/media/image/logo", (string?)content["venue-logo"]!["imageUrl"]);
        Assert.Equal("/media/image/kj", (string?)content["host-logo"]!["imageUrl"]);

        var code = content["guest-qr-code"]!;
        Assert.StartsWith("data:image/svg+xml,", (string?)code["imageUrl"]);
        Assert.Equal((21, 3), ((int)code["modules"]!, (int)code["safeZone"]!));

        // The bar draws from the words, never from content.
        Assert.Null(content["lyric-progress"]);
    }

    /// <summary>The screen shows nothing for these, so neither does the preview.</summary>
    [Fact]
    public void AComponentWithNothingToShow_IsSentNoContent()
    {
        var model = Model();
        model.QrCodeSource = null;
        model.VenueLogoMediaId = null;
        model.HostLogoMediaId = null;

        var content = Contents(ScreenPreviewMessages.Build(model));

        Assert.Null(content["guest-qr-code"]);
        Assert.Null(content["venue-logo"]);
        Assert.Null(content["host-logo"]);
        Assert.NotNull(ScreenPreviewMessages.NothingShownReason(ScreenItem.GuestQrCode, model));
        Assert.Equal("No venue logo chosen", ScreenPreviewMessages.NothingShownReason(ScreenItem.VenueLogo, model));
        Assert.Equal("No host logo chosen", ScreenPreviewMessages.NothingShownReason(ScreenItem.HostLogo, model));
    }

    /// <summary>The placeholder image is the idle card's: it no longer stands in for the venue's logo.</summary>
    [Fact]
    public void ThePlaceholderImage_IsNotTheVenueLogo()
    {
        var model = Model();
        model.BrandingImageMediaId = Guid.NewGuid();
        model.VenueLogoMediaId = null;

        var content = Contents(ScreenPreviewMessages.Build(model, venueLogoUrl: "/media/image/logo"));

        Assert.Null(content["venue-logo"]);
        Assert.Equal("No venue logo chosen", ScreenPreviewMessages.NothingShownReason(ScreenItem.VenueLogo, model));
    }

    /// <summary>Each logo draws from its own setting: one chosen leaves the other empty.</summary>
    [Fact]
    public void EachLogo_ShowsOnlyWhenItsOwnSettingIsChosen()
    {
        var model = Model();
        model.VenueLogoMediaId = null;
        model.HostLogoMediaId = Guid.NewGuid();

        var content = Contents(ScreenPreviewMessages.Build(model, venueLogoUrl: "/media/image/logo", hostLogoUrl: "/media/image/kj"));

        Assert.Null(content["venue-logo"]);
        Assert.Equal("/media/image/kj", (string?)content["host-logo"]!["imageUrl"]);
        Assert.Null(ScreenPreviewMessages.NothingShownReason(ScreenItem.HostLogo, model));
    }

    [Fact]
    public void TheMarquee_NamesMadeUpSingersInTheVenuesColorsAndDivider()
    {
        var model = Model();
        model.ThemePrimaryColor = "#112233";
        model.MarqueeDividerShape = MarqueeDividerShape.Star;
        model.MarqueeMessage = "Two-for-one wings";

        var marquee = Contents(ScreenPreviewMessages.Build(model))["marquee"]!;

        Assert.Equal("#112233", (string?)marquee["singerColor"]);
        Assert.Equal("\u2605", (string?)marquee["dividerGlyph"]);
        Assert.Equal("Two-for-one wings", (string?)marquee["message"]);
        var entries = marquee["entries"]!.AsArray().Select(e => ((string?)e!["kind"], (string?)e["text"])).ToList();
        Assert.Contains(("singer", ScreenPreviewMessages.SampleQueue[0].Singer), entries);
        Assert.Contains(entries, e => e.Item1 == "separator");
    }

    /// <summary>The preview's counts come from its made-up queue: three singers, one with no song yet.</summary>
    [Fact]
    public void TheMarquee_CountsTheMadeUpQueue()
    {
        var model = Model();
        model.MarqueeMessage = "{singers-count} singers, {songs-count} songs";

        var marquee = Contents(ScreenPreviewMessages.Build(model))["marquee"]!;

        Assert.Equal("3 singers, 2 songs", (string?)marquee["message"]);
    }

    /// <summary>The made-up queue holds a singer with no song, worded as the screen words one, so the
    /// preview shows what such a singer gets before the room does.</summary>
    [Fact]
    public void TheMarquee_ShowsTheSingerWithNoSongAsTheScreenWill()
    {
        var model = Model();
        var (singer, song, _) = ScreenPreviewMessages.SampleQueue[1];
        Assert.Null(song);
        Assert.Equal(
            [("other", "2"), ("other", ". "), ("singer", singer)],
            MarqueeEntries(model).SkipWhile(e => e.Kind != "separator").Skip(1).TakeWhile(e => e.Kind != "separator"));
    }

    [Fact]
    public void TheMarquee_UsesTheVenuesNoSongFormat()
    {
        var model = Model();
        model.MarqueeNoSongFormat = "#{position} {singer}";

        var (singer, _, _) = ScreenPreviewMessages.SampleQueue[1];
        Assert.Equal(
            [("other", "#"), ("other", "2"), ("other", " "), ("singer", singer)],
            MarqueeEntries(model).SkipWhile(e => e.Kind != "separator").Skip(1).TakeWhile(e => e.Kind != "separator"));
    }

    /// <summary>The preview scrolls the band as the screen will: once per pass when the venue says so.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMarquee_CarriesOncePerPass(bool once)
    {
        var model = Model();
        model.MarqueeOncePerPass = once;

        var marquee = Contents(ScreenPreviewMessages.Build(model))["marquee"]!;

        Assert.Equal(once, (bool?)marquee["oncePerPass"]);
    }

    /// <summary>The preview names the host picked tonight, as the screen will.</summary>
    [Fact]
    public void TheMarquee_NamesThePickedHost()
    {
        var model = Model();
        model.MarqueeMessage = "Your host: {host-name}";

        var marquee = Contents(ScreenPreviewMessages.Build(model, hostName: "Mike"))["marquee"]!;

        Assert.Equal("Your host: Mike", (string?)marquee["message"]);
    }

    /// <summary>With no wording of its own a venue's band reads "song - singer", on the screen and here.</summary>
    [Fact]
    public void TheMarquee_WithNoEntryFormat_ReadsAsTheScreensDefault()
    {
        var model = Model();
        model.MarqueeEntryFormat = null;

        var (singer, song, _) = ScreenPreviewMessages.SampleQueue[0];
        Assert.Equal(
            [("other", "1"), ("other", ". "), ("song", song), ("other", " - "), ("singer", singer)],
            MarqueeEntries(model).Take(5));
    }

    [Fact]
    public void TheMarquee_FollowsTheVenuesEntryFormat()
    {
        var model = Model();
        model.MarqueeEntryFormat = "#{position} {singer}: {song} by {artist}";

        var (singer, song, artist) = ScreenPreviewMessages.SampleQueue[0];
        Assert.Equal(
            [("other", "#"), ("other", "1"), ("other", " "), ("singer", singer), ("other", ": "), ("song", song), ("other", " by "), ("song", artist)],
            MarqueeEntries(model).Take(8));
    }

    /// <summary>A count of none is a message-only band, as on the screen.</summary>
    [Fact]
    public void TheMarquee_WithASingerCountOfZero_NamesNobody()
    {
        var model = Model();
        model.MarqueeSingerCount = 0;

        Assert.Empty(MarqueeEntries(model));
    }

    /// <summary>Resolved the one way every display resolves a venue's colors.</summary>
    [Fact]
    public void TheTheme_IsTheVenuesResolvedColors()
    {
        var model = Model();
        model.ThemeHighlightColor = "#aabbcc";
        model.ThemeShadowColor = "#010203";

        var theme = ScreenPreviewMessages.Build(model)[0];

        Assert.Equal("screen-theme", (string?)theme["type"]);
        Assert.Equal("#aabbcc", (string?)theme["lyricsSung"]);
        Assert.Equal("#010203", (string?)theme["background"]);
    }

    [Fact]
    public void TheWords_AreMadeUpAndTimed_WithAnIntroCard()
    {
        var words = ScreenPreviewMessages.Build(Model()).Single(m => (string?)m["type"] == "timed-lyrics");

        var lyrics = words["lyrics"]!;
        Assert.True((double)lyrics["durationSeconds"]! > 0);
        var pages = lyrics["pages"]!.AsArray();
        Assert.NotEmpty(pages);
        var firstWord = pages[0]!["lines"]![0]!["syllables"]![0]!;
        Assert.True((double)firstWord["startSeconds"]! > 0, "the song needs an intro before its first word");
        Assert.Equal(ScreenPreviewMessages.SampleTitle, (string?)words["intro"]!["title"]);
    }

    [Theory]
    [InlineData(LyricProgress.Off, null)]
    [InlineData(LyricProgress.Outro, "outro")]
    [InlineData(LyricProgress.Bars, "bars")]
    public void TheWords_CarryTheVenuesLyricProgress(LyricProgress mode, string? expected)
    {
        var model = Model();
        model.LyricProgress = mode;

        var progress = ScreenPreviewMessages.Build(model).Single(m => (string?)m["type"] == "timed-lyrics")["progress"];

        Assert.Equal(expected, (string?)progress?["mode"]);
        if (mode == LyricProgress.Bars)
            Assert.NotEmpty(progress!["lanes"]!.AsArray());
    }

    [Fact]
    public void TheNextSingerCard_IsAMadeUpSingerOverTheVenuesBackground()
    {
        var model = Model();
        model.NextSingerBackground = NextSingerBackground.Visualisation;

        var card = ScreenPreviewMessages.Build(model).Single(m => (string?)m["type"] == "next-singer");

        Assert.Equal(ScreenPreviewMessages.SampleQueue[0].Singer, (string?)card["singer"]);
        Assert.Equal("visualisation", (string?)card["background"]);
    }

    /// <summary>Every moment the page can be asked for is one ScreenComponents names.</summary>
    [Fact]
    public void MomentKey_IsTheComponentsMomentKey()
        => Assert.Equal(
            ScreenComponents.Moments.Select(m => m.Key),
            ScreenComponents.Moments.Select(m => ScreenPreviewMessages.MomentKey(m.Moment)));

    private static Dictionary<string, JsonObject?> Contents(IEnumerable<JsonObject> messages)
        => messages.Where(m => (string?)m["type"] == "screen-component")
            .ToDictionary(m => (string)m["key"]!, m => m["content"]?.AsObject());

    private static List<(string? Kind, string? Text)> MarqueeEntries(EditVenueModel model)
        => Contents(ScreenPreviewMessages.Build(model))["marquee"]!["entries"]!.AsArray()
            .Select(e => ((string?)e!["kind"], (string?)e["text"])).ToList();

    private static EditVenueModel Model()
        => EditVenueModel.From(new Venue { Name = "The Lounge" });

    /// <summary>The preview's theme is the screen's own message for the same venue, field for field,
    /// so the editor never shows colors or a card the room would not get.</summary>
    [Fact]
    public void Theme_IsWhatTheScreenAppSendsThePageForTheSameVenue()
    {
        var model = Model();
        model.ThemePrimaryColor = "#111111";
        model.ThemeHighlightColor = "#aabbcc";
        model.ThemeTextColor = "#eeeeee";
        model.ThemeShadowColor = "#010203";
        model.NextSingerPanelEdgeColor = "#ffff00";
        model.NextSingerWordEdgeColor = "#000001";
        model.NextSingerPanelOpacity = 90;
        model.NextSingerPanelBlur = NextSingerPanelBlur.Strong;
        model.NextSingerPanelEdge = NextSingerPanelEdge.Thick;
        model.NextSingerWordEdge = NextSingerWordEdge.Glow;
        model.NextSingerFullStrengthLines = true;
        model.NextSingerNameSize = NextSingerNameSize.Large;
        var venue = new Venue { Name = model.Name };
        model.ApplyTo(venue);

        var sent = new List<string>();
        var player = new KHost.LocalScreen.StreamMediaPlayer(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<KHost.LocalScreen.StreamMediaPlayer>.Instance) { SendToBrowser = sent.Add };
        player.SetScreenTheme(KHost.Domain.Services.Displays.LocalScreen.ScreenOverlayBuilders.BuildScreenTheme(venue.Settings));

        var preview = ScreenPreviewMessages.Build(model)[0];
        var screen = JsonNode.Parse(Assert.Single(sent));
        Assert.True(JsonNode.DeepEquals(screen, preview), $"screen {screen!.ToJsonString()}\npreview {preview.ToJsonString()}");
    }
}
