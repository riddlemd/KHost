// What the screen draws over the whole picture rather than in a row: the next-singer card, the idle
// picture (or the venue's idle visualization in its place) and the venue's colors. None of it touches the transport, so the player hands it the few
// things it shares and asks it to draw. The marquee, codes and cards are components of their own
// (components/), placed by the screen layout.

// How a still fills a screen of another shape, from the host's word to CSS: fit shows all of it, fill
// fills and crops, stretch distorts, original is native pixels centered.
const STILL_SCALING = { fit: 'contain', fill: 'cover', stretch: 'fill', original: 'none' };

// What the next-singer card may be drawn over, as the host spells it.
const CARD_BACKGROUNDS = ['over', 'blackout', 'visualisation'];

// The "Up next" card's look, from the host's words to what its rules draw. Sized off the shorter
// side like the rest of the card; the word edges in em, so they follow each line's own size.
const NEXT_BLUR = { off: null, light: '0.6vmin', strong: '1.5vmin' };
const NEXT_PANEL_EDGE = { none: null, thin: '0.25vmin', thick: '0.6vmin' };
const NEXT_NAME_SCALE = { small: '0.8', medium: null, large: '1.25' };
const NEXT_WORD_SHADOW = {
    shadow: '0 0.08em 0.15em var(--next-word-edge, #000), 0 0 0.12em var(--next-word-edge, #000), 0 0 0.06em var(--next-word-edge, #000)',
    glow: '0 0 0.25em var(--next-word-edge, #000), 0 0 0.5em var(--next-word-edge, #000)',
};

function createScreenChrome({
    doc,
    overlay,
    visualizer,
    background,
    loadVisualizerLevels,
    elementAudioSource,
    releaseElementTap,
    // Told whenever the next-singer card goes up or down (the layout's components sit it out).
    onNextSingerCard = () => {},
    // This computer's own sound (system-audio.js), where the screen can hear it; null where it can't.
    systemAudio = null,
}) {
    const still = doc.getElementById('still');
    const placeholder = doc.getElementById('placeholder');
    const nextSinger = doc.getElementById('nextSinger');

    // Whether the visualizer on screen is the card's rather than a song's.
    let cardVisualizer = false;

    // The venue's look while nothing plays (the host's idle visualizer, never a video), drawn in place of
    // its picture, or null for a venue that shows its picture. Kept through a song, so the placeholder
    // never comes back over the room between the song's end and the host sending it again.
    let idleLook = null;
    // Whether the visualizer on screen is the idle look rather than a song's or the card's.
    let idleVisualizer = false;
    // A song has played since the idle look last came: the host picks the next for the stretch after it,
    // so the old one is not put back at the song's end (the room would see it swap a moment later).
    let idleLookStale = false;
    // The venue shows a blank screen while nothing plays: no picture and no placeholder text. Kept
    // through songs and the card, until the host sends the venue's picture or a plain hide.
    let blankIdle = false;

    // From a new song's load until it plays: the idle look stays up meanwhile, as the picture does.
    let songLoadingUp = false;
    // From the host's stop until its fade runs out (or a play takes the song back).
    let songFading = false;

    // A song has the screen: the venue's picture is kept (hidden) for when it is over, never drawn
    // over the song, since the still sits above it.
    let songUp = false;

    // The venue's own picture, as last shown, or null when it has none. An ad's still is drawn on the
    // same element, so a song loaded straight over an ad puts this back at its end, not the ad.
    let venueStill = null;
    let adUp = false;

    // Whether the still up arrived after the host's last stop, while its fade ran out: the next
    // program's (a still ad replacing a video ad), which the fade's end leaves up rather than putting
    // the venue's picture back.
    let stopSeen = false;
    let stillSinceStop = false;

    // A new song has loaded over the card: the card goes when that song plays, not before, so the room
    // never sees the picture or the placeholder between the announcement and the song.
    let cardGoesOnPlay = false;

    /// A still from the host: the venue's card or an ad. Only sent while no song is on.
    function showStill(message) {
        if (stopSeen) stillSinceStop = true;
        songUp = false;
        songLoadingUp = false;
        adUp = message.ad === true;
        // An ad's still covers the idle look, which the host sends again once the ad is over; the venue's
        // own picture means the venue no longer draws one.
        if (adUp) stopIdleVisualizer();
        else forgetIdleLook();
        // An ad shows over the blank, which comes back at its end (a joiner learns of it from the ad);
        // the venue's picture replaces it.
        if (adUp && message.blank === true) blankIdle = true;
        if (!adUp) {
            venueStill = { url: message.url, scaling: message.scaling };
            blankIdle = false;
        }
        // The placeholder is the 'nothing here' card, so it goes while a still is up.
        placeholder.hidden = true;
        still.style.objectFit = STILL_SCALING[message.scaling] || 'contain';
        still.setAttribute('src', message.url);
        still.hidden = false;
        keepCardBackground();
    }

    /// Black or a visualization behind the card replaces the venue's picture while the card is up; a
    /// picture arriving meanwhile waits behind it until the card goes (clearNextSinger redraws it).
    function keepCardBackground() {
        if (nextSinger.hidden || nextSinger.dataset.background === 'over') return;

        still.hidden = true;
        placeholder.hidden = true;
    }

    /// Takes the still down. For a song it stays up until the song draws (songDrawing), and is kept
    /// after that: the page puts the venue's picture back the moment a stop's fade ends, ahead of the
    /// host's copy. Either gap left empty showed the placeholder ("KHost"). Otherwise the picture is
    /// gone, and the placeholder is what an empty screen looks like, unless the venue asks for a blank.
    function hideStill(message) {
        // The song has the screen only once it plays (songDrawing); until then the picture stays up.
        if (message && message.forSong) return;

        blankIdle = message?.blank === true;
        songUp = false;
        songLoadingUp = false;
        adUp = false;
        venueStill = null;
        still.removeAttribute('src');
        // The placeholder, unless the venue's idle look stands in for its picture.
        showIdlePicture();
        keepCardBackground();
    }

    /// The song is playing, so it has the screen: the still sits above it and goes, and so does a
    /// card the song loaded over.
    function songDrawing() {
        songUp = true;
        songLoadingUp = false;
        songFading = false;
        still.hidden = true;
        placeholder.hidden = true;
        // A song that drew a look of its own took the visualizer over at its load; one with none is
        // never left playing under the idle look.
        stopIdleVisualizer();
        if (idleLook) idleLookStale = true;
        if (cardGoesOnPlay) clearNextSinger();
        else retapIdleAudio();
    }

    /// A new song (not a reload of this one) has loaded: it takes the card down once it plays.
    function songLoading() {
        songLoadingUp = true;
        if (!nextSinger.hidden) cardGoesOnPlay = true;
    }

    /// The loading song's own visualizer setting, arriving before it plays. Over the card's
    /// visualization, one the song draws takes it over (the card no longer owns it, so its going leaves
    /// it up); one turned off leaves the card's up until the song plays. False: leave the visualizer be.
    function songVisualizer(enabled) {
        if (idleVisualizer) {
            // The song's own look replaces the idle one (kept, for after the song).
            if (enabled) {
                idleVisualizer = false;
                releaseSystemAudio();
                return true;
            }

            // A song with none leaves the idle look up until it plays.
            if (songLoadingUp) return false;

            // The host taking it down with no song about: an ad's still, or a venue that no longer has one.
            forgetIdleLook();
            return true;
        }

        if (!enabled && idleLook && !songUp && !songFading && !songLoadingUp) forgetIdleLook();

        if (!cardVisualizer) return true;
        if (!enabled) return false;

        cardVisualizer = false;
        releaseSystemAudio();
        return true;
    }

    /// The host's stop has arrived; its fade runs out in songEnded, unless a play takes the song back.
    function songStopping() {
        stopSeen = true;
        stillSinceStop = false;
        songFading = true;
    }

    /// A stop's fade has run out: the screen is the venue's again.
    function songEnded() {
        songUp = false;
        songFading = false;
        songLoadingUp = false;
        // The fade took down whatever the visualizer drew, the idle look included.
        if (!visualizer.active) idleVisualizer = false;
        // A song stopped before it played took nothing: the card stays for whoever comes next.
        cardGoesOnPlay = false;
        if (adUp && !stillSinceStop) putVenueStillBack();
        showIdlePicture();
        // A card left up over the song hears the computer again.
        retapIdleAudio();
    }

    /// The song was loaded over an ad's still, which it kept: the venue's picture goes back on the
    /// element instead, or nothing when the venue has none.
    function putVenueStillBack() {
        adUp = false;
        if (!venueStill) {
            still.removeAttribute('src');
            return;
        }

        still.style.objectFit = STILL_SCALING[venueStill.scaling] || 'contain';
        still.setAttribute('src', venueStill.url);
    }

    /// Names who is up, over the whole picture. It stays until clearNextSinger: the host's
    /// hide-next-singer or a new song's load (player.js), never a picture coming or going.
    function showNextSinger(message) {
        nextSinger.querySelector('.kh-next__singer').textContent = message.singer || '';

        const song = nextSinger.querySelector('.kh-next__song');
        // A singer on the list with nothing queued is named alone rather than under an empty line.
        song.textContent = message.artist ? `${message.song} - ${message.artist}` : (message.song || '');
        song.hidden = !message.song;

        const background = CARD_BACKGROUNDS.includes(message.background) ? message.background : 'over';
        // Another announcement over this one may ask for something else behind it.
        if (background !== 'visualisation') stopCardVisualizer();

        nextSinger.dataset.background = background;
        nextSinger.hidden = false;
        onNextSingerCard(true);

        if (background === 'over') {
            showIdlePicture();
            return;
        }

        // Black, or a visualization, replaces the venue's picture, so it goes while the card is up.
        still.hidden = true;
        placeholder.hidden = true;
        if (background === 'visualisation') startCardVisualizer(message.visualizer);
    }

    /// Puts the card's visualization up, unless a song's is already drawing: the card sits over that
    /// one and leaves it to the song. One that cannot be drawn leaves the card over the venue's picture.
    function startCardVisualizer(card) {
        if (!card || (visualizer.active && !cardVisualizer)) return;

        // The card never plays a video; one sent here draws nothing, leaving the card over the picture.
        const { videoUrl, ...look } = card;

        cardVisualizer = true;
        visualizer.setLook(look);
        // No song to read levels from. It hears the break music where the page can tap it (not on an
        // engine without captureStream, nor a provider playing outside the page); else it draws its
        // idle motion.
        loadVisualizerLevels(null);
        visualizer.freeze(false);
        visualizer.setAudio(idleAudioSource());
        visualizer.show(look).then((up) => {
            if (up || !cardVisualizer || nextSinger.hidden) return;

            cardVisualizer = false;
            releaseSystemAudio();
            nextSinger.dataset.background = 'over';
            showIdlePicture();
        });
    }

    /// Takes down only what the card put up.
    function stopCardVisualizer() {
        if (!cardVisualizer) return;

        cardVisualizer = false;
        visualizer.hide();
        visualizer.setAudio(null);
        releaseElementTap();
        releaseSystemAudio();
    }

    /// The host's idle visualizer: the venue's look while nothing plays, in place of its picture. Drawn
    /// at once, unless a song still holds the screen (it then waits for the song's end); over the
    /// card's visualization, it takes the visualizer over and the card sits over it.
    function showIdleVisualizer(message) {
        if (message.enabled !== true) {
            forgetIdleLook();
            showIdlePicture();
            return;
        }

        // Never a video while nothing plays.
        const { videoUrl, ...look } = message;
        idleLook = look;
        idleLookStale = false;
        if (songUp || songFading || adUp) return;

        cardVisualizer = false;
        startIdleVisualizer(look);
        showIdlePicture();
    }

    /// Puts the idle look up, hearing the break music where the page can tap it (not a provider playing
    /// outside the page): else it draws its idle motion, as the card's does. One the screen cannot draw
    /// leaves the placeholder.
    function startIdleVisualizer(look) {
        idleVisualizer = true;
        visualizer.setLook(look);
        loadVisualizerLevels(null);
        visualizer.freeze(false);
        visualizer.setAudio(idleAudioSource());
        visualizer.show(look).then((up) => {
            if (up || !idleVisualizer) return;

            idleVisualizer = false;
            releaseSystemAudio();
            idleLook = null;
            showIdlePicture();
        });
    }

    /// Takes down only what the idle look put up; the look itself is kept.
    function stopIdleVisualizer() {
        if (!idleVisualizer) return;

        idleVisualizer = false;
        visualizer.hide();
        visualizer.setAudio(null);
        releaseElementTap();
        releaseSystemAudio();
    }

    /// The venue no longer draws an idle look.
    function forgetIdleLook() {
        idleLook = null;
        idleLookStale = false;
        stopIdleVisualizer();
    }

    /// What the idle look and the card's hear: the page's own break music while it plays (tapped
    /// directly), else this computer's sound where the screen can hear it (break music in another app),
    /// else the break music element as before (silence until it plays: the look draws its own motion).
    /// Never the computer while a song has the screen: the card can sit over one, and nothing listens then.
    function idleAudioSource() {
        if (!backgroundPlaying() && !songUp && systemAudio) {
            const computer = systemAudio.listen();
            if (computer) {
                releaseElementTap();
                return computer;
            }
        }

        releaseSystemAudio();
        return elementAudioSource(background);
    }

    function backgroundPlaying() {
        // An element that plays to its end pauses itself, so paused alone says it.
        return background.paused === false;
    }

    function releaseSystemAudio() {
        if (systemAudio) systemAudio.release();
    }

    /// Asked whenever what the looks could hear moves: the break music starting, pausing or ending, or
    /// the computer's sound coming or going.
    function retapIdleAudio() {
        if (cardVisualizer || idleVisualizer) visualizer.setAudio(idleAudioSource());
    }

    // The next break-music track is a new source, so the card's or the idle look's tap follows it; one
    // that stops hands them to the computer's sound.
    for (const type of ['playing', 'pause', 'ended', 'emptied']) background.addEventListener(type, retapIdleAudio);
    if (systemAudio) systemAudio.onChange(retapIdleAudio);

    /// Takes the card down, for the host's hide-next-singer or a new song loading. Deliberately not
    /// every command: a picture, a marquee or a code update is not somebody taking the screen back,
    /// and would cancel an announcement the host had only just made.
    function clearNextSinger() {
        cardGoesOnPlay = false;
        if (nextSinger.hidden) return;

        nextSinger.hidden = true;
        onNextSingerCard(false);
        stopCardVisualizer();
        showIdlePicture();
    }

    /// The venue's still if it set one, else the placeholder. Asked of the still's source, not its
    /// visibility: the card hid the still, and the host does not resend a picture it never took down.
    /// A venue with an idle look shows that instead, and never the placeholder: put back up once nothing
    /// else holds the visualizer, unless a song played since it came (the host's next one is on its way).
    /// A venue showing a blank gets neither picture nor placeholder.
    function showIdlePicture() {
        if (songUp) {
            still.hidden = true;
            placeholder.hidden = true;
            return;
        }

        if (idleLook && !adUp) {
            still.hidden = true;
            placeholder.hidden = true;
            if (!songFading && !idleLookStale && !idleVisualizer && !visualizer.active) startIdleVisualizer(idleLook);
            return;
        }

        if (blankIdle && !adUp) {
            still.hidden = true;
            placeholder.hidden = true;
            return;
        }

        still.hidden = !still.getAttribute('src');
        placeholder.hidden = !still.hidden;
    }

    /// The venue's colors. Each is a CSS custom property the page's rules read with their own color as
    /// the fallback, so a null removes it and puts that part back in the page's own color.
    function setScreenTheme(message) {
        const root = doc.documentElement.style;
        const properties = {
            '--screen-bg': message.background,
            '--intro-fg': message.introText,
            '--intro-outline': message.introOutline,
            '--next-fg': message.nextSingerText,
            '--next-name-fg': message.nextSingerName,
            '--next-panel': message.nextSingerPanel,
            '--break-fg': message.breakMusicCardText,
            '--break-bg': message.breakMusicCardBackground,
            '--qr-frame': message.qrCodeFrame,
            '--qr-caption': message.qrCodeCaption,
            // The singer's name on the "On the mic" component is drawn in it.
            '--lyrics-sung': message.lyricsSung,
        };
        Object.assign(properties, nextSingerCardLook(message));
        for (const [name, value] of Object.entries(properties)) {
            if (value) root.setProperty(name, value);
            else root.removeProperty(name);
        }

        overlay.setColors({ sung: message.lyricsSung, unsung: message.lyricsUnsung, outline: message.lyricsOutline });
    }

    /// The "Up next" card beyond its colors, as the properties its rules read. A choice the message
    /// leaves out, or names no choice the page knows, removes the property and leaves the card's own.
    function nextSingerCardLook(message) {
        const edge = message.nextSingerWordEdgeColor || null;
        const opacity = Number.isFinite(message.nextSingerPanelOpacity)
            ? `${Math.min(100, Math.max(0, message.nextSingerPanelOpacity))}%`
            : null;
        return {
            '--next-panel-edge': message.nextSingerPanelEdgeColor,
            '--next-word-edge': edge,
            '--next-panel-opacity': opacity,
            '--next-panel-blur': NEXT_BLUR[message.nextSingerPanelBlur] ?? null,
            '--next-panel-edge-width': NEXT_PANEL_EDGE[message.nextSingerPanelEdge] ?? null,
            '--next-word-stroke': message.nextSingerWordEdge === 'outline' ? '0.14em' : null,
            '--next-word-shadow': NEXT_WORD_SHADOW[message.nextSingerWordEdge] ?? null,
            '--next-label-strength': message.nextSingerFullStrengthLines ? '1' : null,
            '--next-song-strength': message.nextSingerFullStrengthLines ? '1' : null,
            '--next-name-scale': NEXT_NAME_SCALE[message.nextSingerNameSize] ?? null,
        };
    }

    return {
        setScreenTheme,
        showNextSinger,
        clearNextSinger,
        showStill,
        hideStill,
        songDrawing,
        songLoading,
        songVisualizer,
        songStopping,
        songEnded,
        showIdleVisualizer,
    };
}
