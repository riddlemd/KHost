using System.Text.Json;
using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace KHost.UnitTests.LocalScreen;

/// <summary>The page reads the layout, each component's content and the screen state by name, so a
/// misspelt field or key places nothing and says nothing.</summary>
public class StreamMediaPlayerScreenComponentTests
{
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];

    public StreamMediaPlayerScreenComponentTests() => _player.SendToBrowser = _sentToPage.Add;

    private JsonElement LastMessage(string type)
    {
        var message = JsonDocument.Parse(_sentToPage[^1]).RootElement;

        Assert.Equal(type, message.GetProperty("type").GetString());

        return message;
    }

    private JsonElement ContentOf(ScreenItem item, ScreenComponentContent? content)
    {
        _player.SetScreenComponent(new SetScreenComponentCommand { Item = item, Content = content });

        var message = LastMessage("screen-component");
        Assert.Equal(ScreenComponents.Info(item).Key, message.GetProperty("key").GetString());

        return message.GetProperty("content");
    }

    private static string[] Words(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public void SetScreenLayout_SpellsEveryComponentRowSizeAndMomentInThePagesWords()
    {
        _player.SetScreenLayout(new SetScreenLayoutCommand
        {
            Items =
            [
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Bottom, Order = 1, Moments = ScreenMoments.BetweenSingers },
                new() { Item = ScreenItem.LyricProgress, Slot = ScreenSlot.Bottom, Order = 0, Size = ScreenItemSize.Small, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Top, Order = 3, Size = ScreenItemSize.ExtraLarge, Moments = ScreenMoments.All },
                new() { Item = ScreenItem.SongTitle, Slot = ScreenSlot.Top, Order = 1, Size = ScreenItemSize.Large, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Order = 0 },
                new() { Item = ScreenItem.UpNext, Slot = ScreenSlot.Off },
                new() { Item = ScreenItem.BreakMusicCard, Slot = ScreenSlot.Bottom, Order = 2 },
                new() { Item = ScreenItem.VenueLogo, Slot = ScreenSlot.Top, Order = 2 },
            ],
            TopGap = 2,
            BottomGap = 1,
            MarginTop = 0.5,
            MarginBottom = 5.1,
            MarginLeft = 1,
            MarginRight = 2.5,
        });

        var message = LastMessage("screen-layout");
        var items = message.GetProperty("items").EnumerateArray().ToArray();

        Assert.Equal(
            ["marquee", "lyric-progress", "guest-qr-code", "song-title", "singer-name", "up-next", "break-music-card", "venue-logo"],
            items.Select(i => i.GetProperty("key").GetString()));
        Assert.Equal(
            ["bottom", "bottom", "top", "top", "top", "off", "bottom", "top"],
            items.Select(i => i.GetProperty("row").GetString()));
        Assert.Equal([1, 0, 3, 1, 0, 0, 2, 2], items.Select(i => i.GetProperty("order").GetInt32()));
        Assert.Equal(
            ["medium", "small", "extra-large", "large", "medium", "medium", "medium", "medium"],
            items.Select(i => i.GetProperty("size").GetString()));

        Assert.Equal(["between"], Words(items[0].GetProperty("moments")));
        Assert.Equal(["singing"], Words(items[1].GetProperty("moments")));
        Assert.Equal(["between", "singing"], Words(items[2].GetProperty("moments")));
        Assert.Empty(Words(items[4].GetProperty("moments")));

        Assert.Equal(2, message.GetProperty("topGap").GetInt32());
        Assert.Equal(1, message.GetProperty("bottomGap").GetInt32());
        var margins = message.GetProperty("edgeMargins");
        Assert.Equal((0.5, 5.1, 1.0, 2.5), (margins.GetProperty("top").GetDouble(), margins.GetProperty("bottom").GetDouble(),
            margins.GetProperty("left").GetDouble(), margins.GetProperty("right").GetDouble()));
        Assert.False(message.GetProperty("draft").GetBoolean());

        // Each named as the host names it, for a draft's stand-in.
        Assert.Equal("Guest QR code", items[2].GetProperty("name").GetString());
    }

    /// <summary>A component a newer host adds is one this page cannot place; it is left out, not
    /// sent as a key the page would misread.</summary>
    [Fact]
    public void SetScreenLayout_AComponentThePageCannotName_IsLeftOut()
    {
        _player.SetScreenLayout(new SetScreenLayoutCommand
        {
            Items =
            [
                new() { Item = (ScreenItem)99, Slot = ScreenSlot.Top },
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Off },
            ],
        });

        var item = Assert.Single(LastMessage("screen-layout").GetProperty("items").EnumerateArray());

        Assert.Equal("marquee", item.GetProperty("key").GetString());
        Assert.Equal("off", item.GetProperty("row").GetString());
    }

    [Fact]
    public void SetScreenComponent_Marquee_CarriesEveryFieldCamelCasedAndEachSegmentsKindAsAWord()
    {
        var content = ContentOf(ScreenItem.Marquee, new MarqueeContent
        {
            Entries =
            [
                new MarqueeSegment { Text = "Ana", Kind = MarqueeSegmentKind.Singer },
                new MarqueeSegment { Text = " - ", Kind = MarqueeSegmentKind.Other },
                new MarqueeSegment { Text = "Hello", Kind = MarqueeSegmentKind.Song },
                new MarqueeSegment { Text = "", Kind = MarqueeSegmentKind.Separator },
            ],
            Message = "Wings till 10",
            BackgroundColor = "#000000",
            TextColor = "#ffffff",
            SingerColor = "#8558fa",
            SongColor = "#33ccff",
            DividerColor = "#888888",
            DividerGlyph = "◆",
            BackgroundOpacityPercent = 70,
            FontSizePixels = 32,
            ScrollSpeed = 120,
            PinLabel = true,
        });

        Assert.Equal(["singer", "other", "song", "separator"], content.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        Assert.Equal("Ana", content.GetProperty("entries")[0].GetProperty("text").GetString());
        Assert.Equal("Wings till 10", content.GetProperty("message").GetString());
        Assert.Equal("#000000", content.GetProperty("backgroundColor").GetString());
        Assert.Equal("#ffffff", content.GetProperty("textColor").GetString());
        Assert.Equal("#8558fa", content.GetProperty("singerColor").GetString());
        Assert.Equal("#33ccff", content.GetProperty("songColor").GetString());
        Assert.Equal("#888888", content.GetProperty("dividerColor").GetString());
        Assert.Equal("◆", content.GetProperty("dividerGlyph").GetString());
        Assert.Equal(70, content.GetProperty("backgroundOpacityPercent").GetInt32());
        Assert.Equal(32, content.GetProperty("fontSizePixels").GetInt32());
        Assert.Equal(120, content.GetProperty("scrollSpeed").GetInt32());
        Assert.True(content.GetProperty("pinLabel").GetBoolean());
    }

    [Fact]
    public void SetScreenComponent_QrCode_CarriesThePictureCaptionModulesAndQuietZone()
    {
        var content = ContentOf(ScreenItem.GuestQrCode, new QrCodeContent
        {
            ImageUrl = "data:image/svg+xml;base64,AAAA",
            Caption = "Request a song",
            Modules = 29,
            SafeZone = 4,
        });

        Assert.Equal("data:image/svg+xml;base64,AAAA", content.GetProperty("imageUrl").GetString());
        Assert.Equal("Request a song", content.GetProperty("caption").GetString());
        Assert.Equal(29, content.GetProperty("modules").GetInt32());
        Assert.Equal(4, content.GetProperty("safeZone").GetInt32());
    }

    [Fact]
    public void SetScreenComponent_EachBadge_CarriesItsFieldsByThePagesNames()
    {
        var card = ContentOf(ScreenItem.BreakMusicCard, new BreakMusicCardContent { Title = "Slow Signal", Artist = "Harbour Lights" });
        Assert.Equal(("Slow Signal", "Harbour Lights"), (card.GetProperty("title").GetString(), card.GetProperty("artist").GetString()));

        var song = ContentOf(ScreenItem.SongTitle, new SongTitleContent { Title = "Neon Harbour", Artist = null });
        Assert.Equal("Neon Harbour", song.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, song.GetProperty("artist").ValueKind);

        var singer = ContentOf(ScreenItem.SingerName, new SingerNameContent { Name = "Jess" });
        Assert.Equal("Jess", singer.GetProperty("name").GetString());

        var next = ContentOf(ScreenItem.UpNext, new UpNextContent { Singer = "Marco", Song = "Paper Comets" });
        Assert.Equal(("Marco", "Paper Comets"), (next.GetProperty("singer").GetString(), next.GetProperty("song").GetString()));

        var logo = ContentOf(ScreenItem.VenueLogo, new VenueLogoContent { ImageUrl = "http://host/media/logo.png" });
        Assert.Equal("http://host/media/logo.png", logo.GetProperty("imageUrl").GetString());
    }

    /// <summary>Nothing to show is said with a null, which the page reads as no room.</summary>
    [Fact]
    public void SetScreenComponent_NoContent_SendsNull()
        => Assert.Equal(JsonValueKind.Null, ContentOf(ScreenItem.UpNext, null).ValueKind);

    /// <summary>A component this screen cannot name is not sent at all.</summary>
    [Fact]
    public void SetScreenComponent_AComponentThePageCannotName_IsNotSent()
    {
        _player.SetScreenComponent(new SetScreenComponentCommand { Item = (ScreenItem)99, Content = new SingerNameContent { Name = "Ana" } });

        Assert.Empty(_sentToPage);
    }

    [Fact]
    public void SetScreenState_CarriesBothFactsByThePagesNames()
    {
        _player.SetScreenState(new SetScreenStateCommand { PerformanceUnderWay = true, BreakMusicPlaying = false });

        var message = LastMessage("screen-state");
        Assert.True(message.GetProperty("performanceUnderWay").GetBoolean());
        Assert.False(message.GetProperty("breakMusicPlaying").GetBoolean());

        _player.SetScreenState(new SetScreenStateCommand { BreakMusicPlaying = true });
        Assert.True(LastMessage("screen-state").GetProperty("breakMusicPlaying").GetBoolean());
    }

    /// <summary>All three reach the page from the host; an unrouted one is only a log warning.</summary>
    [Fact]
    public async Task TheController_HandsAllThreeCommandsToThePage()
    {
        var client = Substitute.For<IScreenClient>();
        await using var controller = new ScreenIpcController(client, _player, NullLogger<ScreenIpcController>.Instance);

        client.CommandReceived += Raise.EventWith(client, new ScreenCommandReceivedEventArgs { Command = new SetScreenLayoutCommand() });
        client.CommandReceived += Raise.EventWith(client, new ScreenCommandReceivedEventArgs
        {
            Command = new SetScreenComponentCommand { Item = ScreenItem.SingerName, Content = new SingerNameContent { Name = "Ana" } },
        });
        client.CommandReceived += Raise.EventWith(client, new ScreenCommandReceivedEventArgs { Command = new SetScreenStateCommand { PerformanceUnderWay = true } });

        // The handler is async void, so the page hears it on its own schedule.
        for (var i = 0; i < 100 && _sentToPage.Count < 3; i++) await Task.Delay(10);

        Assert.Contains(_sentToPage, m => m.Contains("\"screen-layout\"", StringComparison.Ordinal));
        Assert.Contains(_sentToPage, m => m.Contains("\"screen-component\"", StringComparison.Ordinal));
        Assert.Contains(_sentToPage, m => m.Contains("\"screen-state\"", StringComparison.Ordinal));
    }
}
