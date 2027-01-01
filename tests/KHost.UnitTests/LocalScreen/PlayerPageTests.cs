using System.Text.RegularExpressions;
using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

public class PlayerPageTests
{
    private static string Page() => ScreenPage.Build(ScreenPageOptions.Screen);

    [Fact]
    public void Build_Always_InlinesThePlayerScript()
    {
        var page = Page();

        // A marker from player.js itself: the page must carry the source, not a reference to it.
        Assert.Contains("window.khostScreen.send", page);
        Assert.DoesNotContain("<script src=\"player.js\"></script>", page);
    }

    // Every tag is swapped for its source; one left behind is a script the page asks a file:// URL
    // for, which is nothing, so the screen throws before it says ready.
    [Theory]
    [InlineData("Screen")]
    [InlineData("Preview")]
    [InlineData("HostDisplay")]
    public void Build_EveryPreset_LeavesNoScriptTagBehind(string preset)
        => Assert.DoesNotMatch(new Regex("<script src="), ScreenPage.Build(ScreenPageOptionsTests.Preset(preset)));

    // The screen is a page like the console: F5 reloads it, and the reloaded player never
    // reconnects. The console's own module is embedded, so both windows cancel the same keys.
    [Fact]
    public void Build_Always_InlinesTheBrowserKeyBlocks()
    {
        var page = Page();

        Assert.Contains("KHostBrowserKeys", page, StringComparison.Ordinal);
        Assert.Contains("data-kh-surface=\"native\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=\"browser-keys.js\"></script>", page);
    }

    // Chromium has no native HLS, so a page that ships without the library plays nothing on
    // Windows. The failure is a black screen, not a build error.
    [Fact]
    public void Build_Always_InlinesHlsJs()
    {
        var page = Page();

        // An event name from the library itself, not one player.js uses: the page must carry
        // the source rather than a reference to it.
        Assert.Contains("MEDIA_ATTACHED", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=\"hls.light.min.js\"></script>", page);
    }

    // The overlay draws the words over the song, so it ships the same way the rest does. Missing,
    // a song with lyrics would play with nothing drawn and no error to say why.
    [Fact]
    public void Build_Always_InlinesTheLyricsOverlay()
    {
        var page = Page();

        Assert.Contains("function createLyricsOverlay", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=\"lyrics-overlay.js\"></script>", page, StringComparison.Ordinal);
    }

    // player.js builds the overlay as it loads, not on a command, so it has to be defined by then
    // — the same ordering rule hls.js is held to below.
    [Fact]
    public void Build_Always_PutsTheLyricsOverlayBeforeThePlayer()
    {
        var page = Page();

        var overlay = page.IndexOf("function createLyricsOverlay", StringComparison.Ordinal);
        var player = page.IndexOf("createLyricsOverlay(lyricsCanvas", StringComparison.Ordinal);

        Assert.True(overlay >= 0, "the overlay is missing from the page");
        Assert.True(player >= 0, "the player never reaches for the overlay");
        Assert.True(overlay < player, "the player would call an overlay that is not defined yet");
    }

    // player.js builds the intro card as it loads, the same ordering rule the overlay is held to.
    [Fact]
    public void Build_Always_PutsTheIntroCardBeforeThePlayer()
    {
        var page = Page();

        var card = page.IndexOf("function createIntroCard", StringComparison.Ordinal);
        var player = page.IndexOf("createIntroCard(introLayer", StringComparison.Ordinal);

        Assert.True(card >= 0, "the intro card is missing from the page");
        Assert.True(player >= 0, "the player never builds the intro card");
        Assert.True(card < player, "the player would call an intro card that is not defined yet");
        Assert.DoesNotContain("<script src=\"intro-card.js\"></script>", page, StringComparison.Ordinal);
    }

    // Each component registers as its file loads, so the registry comes first; the layout builds
    // every registered component when the player creates it, so every component comes before that.
    [Fact]
    public void Build_Always_PutsTheRegistryThenEveryComponentBeforeTheLayoutIsBuilt()
    {
        var page = Page();

        var registry = page.IndexOf("function registerComponent(", StringComparison.Ordinal);
        var layout = page.IndexOf("function createScreenLayout(", StringComparison.Ordinal);
        var built = page.IndexOf("createScreenLayout({ doc: document", StringComparison.Ordinal);

        Assert.True(registry >= 0, "the component registry is missing from the page");
        Assert.True(layout > registry, "the layout would read a registry that is not defined yet");
        Assert.True(built > layout, "the player would build a layout that is not defined yet");

        foreach (var key in new[] { "marquee", "lyric-progress", "guest-qr-code", "song-title", "singer-name", "up-next", "break-music-card", "venue-logo", "host-logo" })
        {
            var registered = page.IndexOf($"registerComponent('{key}'", StringComparison.Ordinal);
            Assert.True(registered > registry, $"{key} registers before the registry exists, or not at all");
            Assert.True(registered < built, $"{key} registers after the layout has built its components");
        }

        // The lyric bar's drawing is defined in its own file before it registers.
        Assert.True(page.IndexOf("function createLyricProgress", StringComparison.Ordinal) < page.IndexOf("registerComponent('lyric-progress'", StringComparison.Ordinal));
    }

    // player.js builds the lead-in hold as it loads; missing, a page throws before it ever says ready.
    [Fact]
    public void Build_Always_PutsTheLeadInBeforeThePlayer()
    {
        var page = Page();

        var leadIn = page.IndexOf("function createLeadInHold", StringComparison.Ordinal);
        var player = page.IndexOf("createLeadInHold(() =>", StringComparison.Ordinal);

        Assert.True(leadIn >= 0, "the lead-in is missing from the page");
        Assert.True(player >= 0, "the player never builds the lead-in");
        Assert.True(leadIn < player, "the player would call a lead-in that is not defined yet");
        Assert.DoesNotContain("<script src=\"lead-in.js\"></script>", page, StringComparison.Ordinal);
    }

    // hls.js has to be defined before player.js reads it to choose a playback path.
    [Fact]
    public void Build_Always_PutsHlsJsBeforeThePlayer()
    {
        var page = Page();

        var library = page.IndexOf("MEDIA_ATTACHED", StringComparison.Ordinal);
        var player = page.IndexOf("Hls.isSupported", StringComparison.Ordinal);

        Assert.True(library >= 0, "the library is missing from the page");
        Assert.True(player >= 0, "the player is missing from the page");
        Assert.True(player > library, "hls.js must be inlined before player.js reads Hls");
    }

    // player.js builds the wake watch as it loads; missing, a page throws before it ever says ready.
    [Fact]
    public void Build_Always_PutsTheWakeWatchBeforeThePlayer()
    {
        var page = Page();

        var watch = page.IndexOf("function createWakeWatch", StringComparison.Ordinal);
        var player = page.IndexOf("createWakeWatch((", StringComparison.Ordinal);

        Assert.True(watch >= 0, "the wake watch is missing from the page");
        Assert.True(player >= 0, "the player never builds the wake watch");
        Assert.True(watch < player, "the player would call a wake watch that is not defined yet");
        Assert.DoesNotContain("<script src=\"wake-watch.js\"></script>", page, StringComparison.Ordinal);
    }

    // The screen talks to its host through the preload's bridge; the preview's stand-in would
    // replace it and the screen would never hear a command.
    [Fact]
    public void Build_Screen_CarriesNoPreviewHost()
    {
        var page = Page();

        Assert.DoesNotContain("function createPreviewHost", page, StringComparison.Ordinal);
        Assert.DoesNotContain(ScreenPage.PreviewHostMarker, page, StringComparison.Ordinal);
    }

    // The console's preview has no host and no preload: its bridge has to be there before player.js
    // looks for one, which it does once, as it loads.
    [Fact]
    public void Build_Preview_PutsThePreviewHostBeforeThePlayerAndAfterWhatItReads()
    {
        var page = ScreenPage.Build(ScreenPageOptions.Preview);

        var host = page.IndexOf("function createPreviewHost", StringComparison.Ordinal);
        var bridge = page.IndexOf("window.khostScreen = screenPreview.bridge;", StringComparison.Ordinal);
        var player = page.IndexOf("if (window.khostScreen) window.khostScreen.receive(handleCommand);", StringComparison.Ordinal);

        Assert.True(host >= 0, "the preview host is missing from the preview");
        Assert.True(bridge > host && player > bridge, "player.js would look for a bridge the preview has not put up yet");
        Assert.True(host > page.IndexOf("function lyricProgressOutroFrom", StringComparison.Ordinal), "the preview reads the outro's start to land the outro moment");
        Assert.True(host > page.IndexOf("function introCardFirstPageAt", StringComparison.Ordinal), "the preview reads the first page to land the intro moment");
    }

    // Everything else is the same page: a preview that differed would show a layout the screen would not.
    [Fact]
    public void Build_Preview_IsTheScreenPagePlusThePreviewHost()
    {
        var screen = ScreenPage.Build(ScreenPageOptions.Screen);
        var preview = ScreenPage.Build(ScreenPageOptions.Preview);
        var hostScript = $"<script>{ScreenPage.ReadResource("screen-ui/preview-host.js")}</script>";

        Assert.Equal(screen, preview.Replace(hostScript, string.Empty, StringComparison.Ordinal));
    }

    // canPlayType answers 'maybe' for mpegurl on both web views, so it can never pick a path,
    // and with the native fallback gone there is no second path for it to pick.
    [Fact]
    public void Build_Always_BranchesOnHlsSupportRatherThanCanPlayType()
    {
        var page = Page();

        Assert.Contains("if (!window.Hls || !Hls.isSupported())", page, StringComparison.Ordinal);
        Assert.DoesNotContain("canPlayType", page, StringComparison.Ordinal);
    }

    // hls.js owns the MediaSource and its URL: a second attach path is how the screen went black
    // once, and srcObject left behind outlives a teardown that only clears src.
    [Fact]
    public void Build_Always_LetsHlsAttachTheElementItself()
    {
        var page = Page();

        Assert.Contains("instance.attachMedia(el);", page, StringComparison.Ordinal);
        Assert.DoesNotContain("srcObject", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_Always_KeepsTheElementsThePlayerDrives()
    {
        var page = Page();

        // Two players, stacked: a rebuilt stream is brought up behind the one still sounding and
        // swapped for it, so the room never hears the join.
        Assert.Contains("id=\"video-b\"", page);
        Assert.Contains("function handOver(arriving)", page, StringComparison.Ordinal);

        Assert.Contains("id=\"video\"", page);
        Assert.Contains("id=\"background\"", page);
        Assert.Contains("id=\"still\"", page);
        Assert.Contains("id=\"placeholder\"", page);
        Assert.Contains("id=\"hostlost\"", page);
    }

    // The bed is a second element rather than a second source on the video: it plays across the
    // gap between songs, and sharing the element would have a song load cut it off.
    [Fact]
    public void Build_Always_HandlesTheBackgroundChannelCommands()
    {
        var page = Page();

        Assert.Contains("'bg-load'", page);
        Assert.Contains("'bg-play'", page);
        Assert.Contains("'bg-pause'", page);
        Assert.Contains("'bg-stop'", page);
        Assert.Contains("'bg-volume'", page);
        Assert.Contains("type: 'bg-ended'", page);
    }

    [Fact]
    public void Build_Always_HandlesTheStillCommands()
    {
        var page = Page();

        Assert.Contains("'show-image'", page);
        Assert.Contains("'hide-image'", page);
    }

    // The three messages StreamMediaPlayer sends for the components; the older per-thing messages
    // are gone, so a handler left for one would be dead code a reader trusts.
    [Fact]
    public void Build_Always_HandlesTheComponentMessagesAndNoneOfTheOldOnes()
    {
        var page = Page();

        Assert.Contains("'screen-layout': screenLayout.setLayout", page, StringComparison.Ordinal);
        Assert.Contains("'screen-component': onScreenComponent", page, StringComparison.Ordinal);
        Assert.Contains("'screen-state': screenLayout.setState", page, StringComparison.Ordinal);

        foreach (var old in new[] { "'marquee':", "'qr-codes':", "'break-music-card':", "'now-showing':" })
            Assert.DoesNotContain(old, page, StringComparison.Ordinal);
    }

    // A screen is rarely the same shape as the picture, so the host's choice has to reach the
    // element as an object-fit rather than the page assuming one.
    [Fact]
    public void Build_Always_MapsEveryScalingModeToAnObjectFit()
    {
        var page = Page();

        Assert.Contains("objectFit", page);
        Assert.Contains("fit: 'contain'", page);
        Assert.Contains("fill: 'cover'", page);
        Assert.Contains("stretch: 'fill'", page);
        Assert.Contains("original: 'none'", page);
    }

    // A stop that leaves a pending handover running lets the swap land mid-fade: the replacement
    // arrives at full volume unramped, so the room hears no fade and the song cuts off in one step.
    [Fact]
    public void Build_Always_DropsAPendingHandoverBeforeFadingOut()
    {
        var page = Page();

        var fade = page[page.IndexOf("async function fadeOutAndStop", StringComparison.Ordinal)..];

        Assert.StartsWith(
            "async function fadeOutAndStop(fadeMs) {\n    const generation = playbackGeneration;\n\n    //",
            fade.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);

        Assert.Contains("cancelHandover();", fade[..600], StringComparison.Ordinal);
    }

    // A context that lived through a sleep can read 'running' and deliver silence; the tap on an
    // encoded song (or the card's break music) would then hold the visualizer on silence all night,
    // since a tap always wins over the host's levels.
    [Fact]
    public void Build_Always_RebuildsTheVisualizerTapOnAFreshContextAfterAWake()
    {
        var page = Page();

        var wake = page[page.IndexOf("const watchForWake = createWakeWatch(", StringComparison.Ordinal)..];
        wake = wake[..wake.IndexOf("\n});", StringComparison.Ordinal)];
        Assert.Contains("rebuildElementTapAfterWake();", wake, StringComparison.Ordinal);

        var rebuild = page[page.IndexOf("function rebuildElementTapAfterWake()", StringComparison.Ordinal)..];
        rebuild = rebuild[..rebuild.IndexOf("\n}", StringComparison.Ordinal)];
        Assert.Contains("elementTapContext = null;", rebuild, StringComparison.Ordinal);
        Assert.Contains("dead.close()", rebuild, StringComparison.Ordinal);
    }

    // A stream whose host side is gone fails on the network for good: reloading it without a cap
    // or a word left the room in silence and the screen's log quiet for the rest of the song.
    [Fact]
    public void Build_Always_BoundsAndReportsNetworkRestarts()
    {
        var page = Page();

        var handler = page[page.IndexOf("function hlsErrorHandler(instance)", StringComparison.Ordinal)..];
        handler = handler[..handler.IndexOf("\n}", StringComparison.Ordinal)];
        var network = handler[handler.IndexOf("Hls.ErrorTypes.NETWORK_ERROR", StringComparison.Ordinal)..];
        network = network[..network.IndexOf("Hls.ErrorTypes.MEDIA_ERROR", StringComparison.Ordinal)];

        Assert.Contains("networkRestarts < MAX_NETWORK_RESTARTS", network, StringComparison.Ordinal);
        Assert.True(
            network.IndexOf("reportError(", StringComparison.Ordinal) is var report and >= 0
            && report < network.IndexOf("instance.startLoad();", StringComparison.Ordinal),
            "each restart is reported before it is made");
    }

    // Two loads inside one crossfade: the older handover's timer outlives it, and would swap in the
    // newer stream before it has sound; and the older crossfade's retire lands on the element the
    // newer handover has just attached to, so the rebuild never arrives.
    [Fact]
    public void Build_Always_LetsNoSupersededHandoverSwapOrRetire()
    {
        var page = Page();

        var handOver = page[page.IndexOf("function handOver(arriving)", StringComparison.Ordinal)..];
        handOver = handOver[..handOver.IndexOf("\n}", StringComparison.Ordinal)];

        // The pair is the token: only the one still in `incoming` may swap.
        Assert.Contains("if (incoming !== arriving) return;", handOver, StringComparison.Ordinal);

        // A crossfade retires its element only while nothing has taken it back.
        Assert.Contains("const stillCrossfading = () => outgoing === leaving;", handOver, StringComparison.Ordinal);
        Assert.Contains("if (outgoing === leaving) dropOutgoing();", handOver, StringComparison.Ordinal);

        // And a handover takes the free element from the crossfade before attaching to it.
        var load = page[page.IndexOf("function load(url, pixelated", StringComparison.Ordinal)..];
        load = load[..load.IndexOf("attach(arriving, url, true);", StringComparison.Ordinal)];
        Assert.Contains("dropOutgoing();", load[load.IndexOf("Something is playing", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    // Checked only after the ramp, a fade the host has already superseded goes on pulling the
    // volume down over the song that replaced it, which arrives and then quietly disappears.
    [Fact]
    public void Build_Always_AbandonsAFadeTheHostHasSuperseded()
    {
        var page = Page();

        var ramp = page[page.IndexOf("async function fadeOutAndStop", StringComparison.Ordinal)..];
        ramp = ramp[..ramp.IndexOf("teardown();", StringComparison.Ordinal)];

        // Inside the tick, not merely after the await it is driving.
        Assert.Contains("() => generation === playbackGeneration", ramp, StringComparison.Ordinal);
        var step = page[page.IndexOf("function rampVolume", StringComparison.Ordinal)..];
        step = step[..step.IndexOf("el.volume =", StringComparison.Ordinal)];
        Assert.Contains("if (!stillCurrent())", step, StringComparison.Ordinal);

        // And the level goes back, or the element the next song is already using stays silent.
        Assert.Contains("element.volume = currentVolume;", ramp, StringComparison.Ordinal);
    }

    // player.js builds the visualizer as it loads, from the engine and the presets; any of the three
    // missing or late and the page throws before it says ready, which is a screen that never comes up.
    [Fact]
    public void Build_Always_PutsTheVisualizerAndItsEngineBeforeThePlayer()
    {
        var page = Page();

        var engine = page.IndexOf("t.butterchurn=e()", StringComparison.Ordinal);
        var presets = page.IndexOf("const VISUALIZER_PRESETS", StringComparison.Ordinal);
        var visualizer = page.IndexOf("function createVisualizer(", StringComparison.Ordinal);
        var player = page.IndexOf("createVisualizer(visualizerCanvas", StringComparison.Ordinal);

        Assert.True(engine >= 0 && presets >= 0 && visualizer >= 0, "the visualizer is not all on the page");
        Assert.True(player > engine && player > presets && player > visualizer,
            "the player would build a visualizer that is not defined yet");
        Assert.DoesNotContain("<script src=\"butterchurn.min.js\"></script>", page, StringComparison.Ordinal);
    }

    // Under the words and over the song's own elements: the other way round it covers the lyrics.
    [Fact]
    public void Build_Always_DrawsTheVisualizerUnderTheWords()
    {
        var page = Page();

        var videoB = page.IndexOf("<video id=\"video-b\"", StringComparison.Ordinal);
        var visualizer = page.IndexOf("<canvas id=\"visualizer\"", StringComparison.Ordinal);
        var lyrics = page.IndexOf("<canvas id=\"lyrics\"", StringComparison.Ordinal);

        Assert.True(videoB >= 0 && visualizer > videoB && lyrics > visualizer,
            "the visualizer must sit after the video elements and before the words in the page");
    }

    // A library video in the visualizer's place: on the stage over the song's own elements, under the words.
    [Fact]
    public void Build_Always_PlaysTheBackdropVideoUnderTheWords()
    {
        var page = Page();

        var stage = page.IndexOf("<div id=\"stage\">", StringComparison.Ordinal);
        var videoB = page.IndexOf("<video id=\"video-b\"", StringComparison.Ordinal);
        var backdrop = page.IndexOf("<video id=\"visualizer-video\"", StringComparison.Ordinal);
        var lyrics = page.IndexOf("<canvas id=\"lyrics\"", StringComparison.Ordinal);

        Assert.True(stage >= 0 && videoB > stage && backdrop > videoB && lyrics > backdrop,
            "the backdrop video must sit on the stage after the song's elements and before the words");
    }

    // Unmuted or without playsinline, a web view refuses to start it unprompted.
    [Fact]
    public void Build_Always_MakesTheBackdropVideoMutedLoopingAndInline()
    {
        var page = Page();

        var tag = Regex.Match(page, "<video id=\"visualizer-video\"[^>]*>").Value;

        Assert.Equal(["hidden", "loop", "muted", "playsinline", "preload=\"auto\""],
            tag.Split(' ', StringSplitOptions.RemoveEmptyEntries)[2..].Select(a => a.TrimEnd('>')).Order());
    }

    // The window is chromeless, so a page shipped without the bar has no way to move or close it.
    [Fact]
    public void Build_Always_InlinesTheTitleBar()
    {
        var page = Page();

        Assert.Contains("function createTitleBar", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=\"title-bar.js\"></script>", page, StringComparison.Ordinal);
    }
}
