// What the screen draws over the whole picture rather than in a row: the next-singer card, the idle
// picture and the venue's colors. None of it touches the transport, so the player hands it the few
// things it shares and asks it to draw. The marquee, codes and cards are components of their own
// (components/), placed by the screen layout.

// How a still fills a screen of another shape, from the host's word to CSS: fit shows all of it, fill
// fills and crops, stretch distorts, original is native pixels centred.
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
    visualiser,
    background,
    loadVisualiserLevels,
    elementAudioSource,
    releaseElementTap,
    // Told whenever the next-singer card goes up or down (the layout's components sit it out).
    onNextSingerCard = () => {},
}) {
    const still = doc.getElementById('still');
    const placeholder = doc.getElementById('placeholder');
    const nextSinger = doc.getElementById('nextSinger');

    // Whether the visualiser on screen is the card's rather than a song's.
    let cardVisualiser = false;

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
        adUp = message.ad === true;
        if (!adUp) venueStill = { url: message.url, scaling: message.scaling };
        // The placeholder is the 'nothing here' card, so it goes while a still is up.
        placeholder.hidden = true;
        still.style.objectFit = STILL_SCALING[message.scaling] || 'contain';
        still.setAttribute('src', message.url);
        still.hidden = false;
        keepCardBackground();
    }

    /// Black or a visualisation behind the card replaces the venue's picture while the card is up; a
    /// picture arriving meanwhile waits behind it until the card goes (clearNextSinger redraws it).
    function keepCardBackground() {
        if (nextSinger.hidden || nextSinger.dataset.background === 'over') return;

        still.hidden = true;
        placeholder.hidden = true;
    }

    /// Takes the still down. For a song it stays up until the song draws (songDrawing), and is kept
    /// after that: the page puts the venue's picture back the moment a stop's fade ends, ahead of the
    /// host's copy. Either gap left empty showed the placeholder ("KHost"). Otherwise the picture is
    /// gone, and the placeholder is what an empty screen looks like.
    function hideStill(message) {
        // The song has the screen only once it plays (songDrawing); until then the picture stays up.
        if (message && message.forSong) return;

        songUp = false;
        adUp = false;
        venueStill = null;
        still.hidden = true;
        still.removeAttribute('src');
        placeholder.hidden = false;
        keepCardBackground();
    }

    /// The song is playing, so it has the screen: the still sits above it and goes, and so does a
    /// card the song loaded over.
    function songDrawing() {
        songUp = true;
        still.hidden = true;
        placeholder.hidden = true;
        if (cardGoesOnPlay) clearNextSinger();
    }

    /// A new song (not a reload of this one) has loaded: it takes the card down once it plays.
    function songLoading() {
        if (!nextSinger.hidden) cardGoesOnPlay = true;
    }

    /// The loading song's own visualiser setting, arriving before it plays. Over the card's
    /// visualisation, one the song draws takes it over (the card no longer owns it, so its going leaves
    /// it up); one turned off leaves the card's up until the song plays. False: leave the visualiser be.
    function songVisualiser(enabled) {
        if (!cardVisualiser) return true;
        if (!enabled) return false;

        cardVisualiser = false;
        return true;
    }

    /// The host's stop has arrived; its fade runs out in songEnded, unless a play takes the song back.
    function songStopping() {
        stopSeen = true;
        stillSinceStop = false;
    }

    /// A stop's fade has run out: the screen is the venue's again.
    function songEnded() {
        songUp = false;
        // A song stopped before it played took nothing: the card stays for whoever comes next.
        cardGoesOnPlay = false;
        if (adUp && !stillSinceStop) putVenueStillBack();
        showIdlePicture();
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
        if (background !== 'visualisation') stopCardVisualiser();

        nextSinger.dataset.background = background;
        nextSinger.hidden = false;
        onNextSingerCard(true);

        if (background === 'over') {
            showIdlePicture();
            return;
        }

        // Black, or a visualisation, replaces the venue's picture, so it goes while the card is up.
        still.hidden = true;
        placeholder.hidden = true;
        if (background === 'visualisation') startCardVisualiser(message.visualiser);
    }

    /// Puts the card's visualisation up, unless a song's is already drawing: the card sits over that
    /// one and leaves it to the song. One that cannot be drawn leaves the card over the venue's picture.
    function startCardVisualiser(card) {
        if (!card || (visualiser.active && !cardVisualiser)) return;

        // The card never plays a video; one sent here draws nothing, leaving the card over the picture.
        const { videoUrl, ...look } = card;

        cardVisualiser = true;
        visualiser.setLook(look);
        // No song to read levels from. It hears the break music where the page can tap it (not on an
        // engine without captureStream, nor a provider playing outside the page); else it draws its
        // idle motion.
        loadVisualiserLevels(null);
        visualiser.freeze(false);
        visualiser.setAudio(elementAudioSource(background));
        visualiser.show(look).then((up) => {
            if (up || !cardVisualiser || nextSinger.hidden) return;

            cardVisualiser = false;
            nextSinger.dataset.background = 'over';
            showIdlePicture();
        });
    }

    /// Takes down only what the card put up.
    function stopCardVisualiser() {
        if (!cardVisualiser) return;

        cardVisualiser = false;
        visualiser.hide();
        visualiser.setAudio(null);
        releaseElementTap();
    }

    // The next break-music track is a new source, so the card's tap follows it.
    background.addEventListener('playing', () => {
        if (cardVisualiser) visualiser.setAudio(elementAudioSource(background));
    });

    /// Takes the card down, for the host's hide-next-singer or a new song loading. Deliberately not
    /// every command: a picture, a marquee or a code update is not somebody taking the screen back,
    /// and would cancel an announcement the host had only just made.
    function clearNextSinger() {
        cardGoesOnPlay = false;
        if (nextSinger.hidden) return;

        nextSinger.hidden = true;
        onNextSingerCard(false);
        stopCardVisualiser();
        showIdlePicture();
    }

    /// The venue's still if it set one, else the placeholder. Asked of the still's source, not its
    /// visibility: the card hid the still, and the host does not resend a picture it never took down.
    function showIdlePicture() {
        if (songUp) {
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
        songVisualiser,
        songStopping,
        songEnded,
    };
}
