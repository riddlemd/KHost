// Plays the host's HLS stream through hls.js (demuxes MPEG-TS in JS, feeds MSE). There is no
// native-HLS path, since a web view that can't run hls.js can't serve as a screen anyway.

// Two players, each an element paired with the hls.js instance driving it. `current` is the one
// the room is hearing; `incoming` is one being brought up to speed behind it, so a rebuilt stream
// can take over without the room hearing the join; `outgoing` is one a crossfade is dissolving out.
const videos = [document.getElementById('video'), document.getElementById('video-b')];
let current = { el: videos[0], hls: null };
let incoming = null;
let outgoing = null;

// Set while the song is playing as separate stems mixed here rather than as one stream the host
// mixed. It stands in for the media element everywhere the transport addresses one.
let stemMixer = null;

/// Whichever element is about to be heard. A handover brings the new stream up to speed behind
/// the one still playing, and this is what the transport and the state report both address.
///
/// A stem mix answers here too, shaped enough like an element that none of those callers has to
/// know which kind of song is playing.
function target() { return stemMixer ?? incoming?.el ?? current.el; }

// Where the stream's zero sits in the song, and how fast it runs against it: a stream opened at a
// seek starts at 0 while the song is minutes in, and the words are written against the song.
let songOffsetSeconds = 0;
let songRate = 1;

// The words drawn over the song, when the host sent any. They follow the element's clock rather
// than one of their own, so there is a single clock in the room and they cannot drift from it.
const lyricsCanvas = document.getElementById('lyrics');

/// The song position in seconds, or null when nothing is holding the song.
function songClock() {
    // A preview holds the clock where its moment lands (preview-host.js); the screen has no preview.
    if (typeof screenPreview !== 'undefined') {
        const held = screenPreview.heldClock();
        if (held !== undefined) return held;
    }

    // Below zero while a lead-in holds the song back, so the card and the bar run on across it.
    if (leadIn.active) return songOffsetSeconds - leadIn.remaining;

    const player = target();

    // A mix's time is arithmetic, valid before its stems decode. Waiting on readyState instead
    // blanks the words and card for as long as a decode outlasts the lead-in.
    if (player && player === stemMixer) return songOffsetSeconds + player.currentTime * songRate;

    if (!player || !player.src || player.readyState < 1) return null;

    return songOffsetSeconds + player.currentTime * songRate;
}

const overlay = createLyricsOverlay(lyricsCanvas, songClock);

// Only a page with a window of its own to move (screen-options.js): the host display is a square in the console.
const titleBar = screenOptions.windowControls
    ? createTitleBar({ doc: document, send, requestFrame: (f) => requestAnimationFrame(f) })
    : null;

// The card heading the words, on the words' own clock. Its layer is what a stop fades, since the
// card sets its own opacity from the clock.
const introLayer = document.getElementById('intro-layer');
const introCard = screenOptions.introCard ? createIntroCard(introLayer, songClock) : createInertIntroCard();

// The lyric bar's outro box goes here, in the words' area; the bar itself is a component.
const outroLayer = document.getElementById('lyric-outro');

// Runs out into the song: the element or the mix is started only once the hold is over.
// Reported at once either way, so the host's clock holds with it rather than a report later.
const leadIn = createLeadInHold(() => {
    startPlayback();
    reportState();
});

// The words as the host sent them, kept so the lead-in's bar can be put on and taken off again.
let words = { lyrics: null, intro: null, leadInSeconds: 0, led: false };

// Every component around the words, where the venue's layout puts it and when. Built after the
// lead-in, since it reads the song clock at once and the clock reads the hold.
const screenLayout = createScreenLayout({ doc: document, clock: songClock, wordsLayer: outroLayer });

// The lyric bar draws on the words' clock, so a stop dims it with them.
const progressLayer = screenLayout.element('lyric-progress');

/// Hands the words to the overlay and the card, with the lead-in's bar on them or without.
function showLyrics(led) {
    words.led = led && words.leadInSeconds > 0;

    const lyrics = words.led ? withLeadInCountIn(words.lyrics, words.leadInSeconds) : words.lyrics;
    overlay.setLyrics(lyrics);
    // Only ever beside words: the host sends none for a picture that carries its own.
    introCard.set(words.intro, lyrics, words.led ? words.leadInSeconds : 0);
}

/// Nothing of the song has been heard yet: a stream opened at zero that has not moved.
function atSongStart() {
    const player = target();
    return songOffsetSeconds === 0 && !(Number(player && player.currentTime) > SONG_START_TOLERANCE_SECONDS);
}

// Under the words, for a song with nothing of its own to show there; the host says when.
const visualizerCanvas = document.getElementById('visualizer');
const visualizerEqCanvas = document.getElementById('visualizer-eq');
const visualizerVideo = document.getElementById('visualizer-video');
// A page built without it (screen-options.js) gets a stand-in: no engine, no canvas context, no frames.
const visualizer = screenOptions.visualizer ? createVisualizer(visualizerCanvas, {
    eqCanvas: visualizerEqCanvas,
    videoEl: visualizerVideo,
    engine: window.butterchurn && window.butterchurn.default,
    presets: VISUALIZER_PRESETS,
    reportError,
    // The words' clock, so a seek, a rebuild's offset and a tempo all land where the words do.
    clock: songClock,
}) : createInertVisualizer();

// A CD+G's own picture, drawn here from the disc's bytes when the venue shows its background behind
// one (the stream is then the song's audio alone): on the words' clock, over the visualizer.
const cdgCanvas = document.getElementById('cdg-picture');
const cdgPicture = screenOptions.cdgDrawing ? createCdgPicture(cdgCanvas, { clock: songClock, reportError }) : createInertCdgPicture();

// A CD+G, streamed or drawn, sits between the layout's rows, so the marquee never covers its top line.
followWordsArea({
    words: document.getElementById('words'),
    root: document.getElementById('screen-layout'),
    style: document.documentElement.style,
    onChange: () => cdgPicture.resize(),
});

/// Draws the graphics a load names, or takes the last song's down. The same song opened again (a key
/// change) keeps its picture up until the new stream's copy of the bytes is in.
function showSongGraphics(message) {
    const graphics = message.graphics;
    if (graphics && graphics.kind === 'cdg' && graphics.url) cdgPicture.show(graphics.url, { keepCurrent: message.reload === true });
    else cdgPicture.clear();
}

// The host's levels for the song, fetched once per URL. A fetch waits for the host's read, so a
// newer URL (or none) arriving meanwhile must win over the answer to an older one.
let visualizerLevelsUrl = null;

function loadVisualizerLevels(url) {
    if (url === visualizerLevelsUrl) return;

    visualizerLevelsUrl = url || null;
    visualizer.setLevels(null);
    if (!visualizerLevelsUrl) return;

    fetch(url)
        .then((response) => (response.ok ? response.arrayBuffer() : null))
        .then((buffer) => {
            if (url !== visualizerLevelsUrl) return;

            const track = buffer ? parseVisualizerLevels(buffer) : null;
            // Without them the picture still moves, just not to the song.
            if (!track) { reportError('visualizer levels: none for this song'); return; }

            visualizer.setLevels(track);
        })
        .catch((e) => { if (url === visualizerLevelsUrl) reportError(`visualizer levels: ${e}`); });
}

// Everything drawn over the song rather than streamed: a stop dims these with the sound.
const songLayers = [visualizerVideo, visualizerCanvas, visualizerEqCanvas, cdgCanvas, lyricsCanvas, introLayer, progressLayer, outroLayer];
const background = document.getElementById('background');
const still = document.getElementById('still');

const hostLost = document.getElementById('hostlost');

// A page built without sound (the host display) can never be heard, and one without the song's picture
// never shows it (screen-options.js).
silenceMediaElements(screenOptions, [...videos, background]);

// The computer's own sound (a Windows screen only): what the idle look and the card's hear while the
// page's own break music isn't playing.
const systemAudio = createSystemAudio({ createContext: () => new AudioContext(), send, reportError });

// Not `chrome`: a global lexical by that name shadows Chromium's own window.chrome.
const screenChrome = createScreenChrome({
    doc: document,
    overlay,
    visualizer,
    background,
    loadVisualizerLevels,
    elementAudioSource,
    releaseElementTap,
    onNextSingerCard: (up) => screenLayout.setNextSingerCard(up),
    systemAudio,
});

// window.khostScreen is the preload's bridge (preload.js); absent when the page runs in a test. A page
// built without reports (the host display) says nothing to anything, whatever bridge it holds.
function send(payload) {
    if (!screenOptions.reports) return;
    if (window.khostScreen) window.khostScreen.send(JSON.stringify(payload));
}

function reportError(message) {
    send({ type: 'error', message: String(message) });
}

let currentVolume = 1;

/// A handover that never becomes ready must not strand the change; take it anyway.
const HANDOVER_TIMEOUT_MS = 4000;
const CROSSFADE_MS = 120;

// A timer tick, not rAF: rAF stops while the window is occluded (see rampVolume).
const VOLUME_RAMP_TICK_MS = 16;

/// How far an element may have run and still count as at the song's start.
const SONG_START_TOLERANCE_SECONDS = 0.05;

/// The host polls nothing; position reaches it only through these reports.
const STATE_REPORT_MS = 250;

/// A window drag reports every frame; the visualizer is resized once it settles.
const VISUALIZER_RESIZE_SETTLE_MS = 150;

// A decode glitch can usually be recovered in place, but a source that never decodes would
// otherwise recover forever, so give up and let the host hear about it.
const MAX_MEDIA_RECOVERIES = 2;

// A fatal network error is hls.js giving up after its own retries. Loading again is worth a few
// tries (an encode carried on in the same playlist), but a stream whose host side is gone would
// otherwise be reloaded forever, in silence, with nothing in the log.
const MAX_NETWORK_RESTARTS = 3;

/// Drops a handover that has not swapped yet, leaving whatever is playing alone.
function cancelHandover() {
    if (!incoming) return;

    destroyHls(incoming.hls);
    retire(incoming.el);
    incoming = null;
}

/// Lets go of the player a crossfade is dissolving out, early when something needs its element.
function dropOutgoing() {
    if (!outgoing) return;

    destroyHls(outgoing.hls);
    retire(outgoing.el);
    outgoing = null;
}

function detachHls() {
    destroyHls(current.hls);
    current.hls = null;

    // A handover still in flight has to go with it, or its element keeps decoding into nothing.
    cancelHandover();
    dropOutgoing();
}

/// One per instance. An instance starts as the incoming half of a handover and becomes the playing
/// one on the swap, so which it is has to be asked when the error arrives, not when it is wired.
function hlsErrorHandler(instance) {
    let mediaRecoveries = 0;
    let networkRestarts = 0;

    // Where the element was at the last restart: having played on past it, that one worked, and a
    // later failure is counted afresh rather than against a song's whole length.
    let restartedAt = null;

    return (_, data) => {
        if (!data.fatal) return;

        // A replacement that fails is dropped, and the stream the room is hearing stays up.
        if (incoming && instance === incoming.hls) {
            reportError(`hls (handover): ${data.details}`);
            cancelHandover();
            return;
        }

        // Retired or replaced: nothing it drives is being heard any more.
        if (instance !== current.hls) return;

        if (data.type === Hls.ErrorTypes.NETWORK_ERROR) {
            const at = instance.media ? instance.media.currentTime : null;
            if (restartedAt !== null && at !== null && at > restartedAt) networkRestarts = 0;

            if (networkRestarts < MAX_NETWORK_RESTARTS) {
                networkRestarts++;
                restartedAt = at;
                reportError(`hls: ${data.details}, loading again (${networkRestarts} of ${MAX_NETWORK_RESTARTS})`);
                instance.startLoad();
                return;
            }
        }

        if (data.type === Hls.ErrorTypes.MEDIA_ERROR && mediaRecoveries < MAX_MEDIA_RECOVERIES) {
            mediaRecoveries++;
            instance.recoverMediaError();
            return;
        }

        reportError(`hls: ${data.details}`);
        detachHls();
    };
}

/// Points the song's player at `url`, paused: the host follows every load with its own play.
/// `reopened` is the host's reload: the same program opened again (a key, tempo or mix change, a
/// play during a stop's fade), which is the only load handed over while the old stream plays on.
function load(url, pixelated, reopened) {
    // Nothing to hand over from: a stopped or unstarted player takes the stream directly, which
    // is the path every fresh song uses and the one that has always worked. A new program (a song
    // after a video ad) takes it too, over whatever is playing: it comes in stopped and waits for
    // the host's play, where a handover would autoplay it under a lead-in's countdown, or for a
    // load the host never follows with a play.
    if (!reopened || !current.hls || current.el.paused || current.el.readyState < 3) {
        setPixelated(current.el, pixelated);
        reveal(current.el);

        detachHls();
        attach(current, url, false);
        return;
    }

    // Something is playing. Bring the replacement up behind it silently, and only swap once it
    // has sound to give. Tearing the old one down first is the gap this exists to remove.
    //
    // A pending handover is superseded rather than raced, and the only free element may be one a
    // crossfade is still dissolving out, which would otherwise retire it under this stream.
    cancelHandover();
    dropOutgoing();
    // Dropping the crossfade also stops the ramp that was bringing the current player up.
    current.el.volume = currentVolume;

    const arriving = { el: videos.find((v) => v !== current.el), hls: null };

    retire(arriving.el);
    setPixelated(arriving.el, pixelated);
    incoming = arriving;

    arriving.el.volume = 0;
    arriving.el.style.transition = 'none';
    arriving.el.style.opacity = '0';

    // No-ops once superseded: handOver swaps only the pair still in `incoming`, and a later load
    // makes a new pair even on the same element.
    const swap = () => {
        clearTimeout(timer);
        handOver(arriving);
    };

    const timer = setTimeout(swap, HANDOVER_TIMEOUT_MS);

    arriving.el.addEventListener('playing', swap, { once: true });

    attach(arriving, url, true);
}

/// Block graphics scaled without smoothing, on the element that is about to show them. Set on every
/// load, so a video that follows a CD+G onto the same element is smoothed again.
function setPixelated(el, pixelated) {
    el.classList.toggle('video--pixelated', pixelated === true);
}

/// Wires one player to a stream. The engine dance below is why this is shared rather than copied.
function attach(player, url, autoplay) {
    if (!window.Hls || !Hls.isSupported()) {
        reportError('this webview cannot run hls.js: no Media Source Extensions');
        return;
    }

    const el = player.el;
    const instance = new Hls({ preferManagedMediaSource: false });
    player.hls = instance;

    instance.on(Hls.Events.ERROR, hlsErrorHandler(instance));
    // Autoplay waits for the manifest: the media element has nothing to play until then.
    instance.on(Hls.Events.MANIFEST_PARSED, () => {
        if (autoplay) el.play().catch((e) => reportError(`play: ${e}`));
    });
    instance.loadSource(url);
    instance.attachMedia(el);
}

// An encoded song is listened to through a capture of its element, never by routing the element
// into WebAudio: createMediaElementSource takes the element's sound away from the speakers for
// good, binds it to one context that a sleep can leave dead, and puts the stop fade and the venue
// level behind a second volume control. Where capture is missing, the visualizer draws
// without the beat rather than risk the song.
let elementTapContext = null;
let elementTap = null;

function elementAudioSource(el) {
    if (typeof el.captureStream !== 'function') return null;

    const media = el.currentSrc;
    if (!media || el.readyState < 2) return null;

    if (elementTap && elementTap.el === el && elementTap.media === media) return elementTap.source;

    try {
        const stream = el.captureStream();
        if (stream.getAudioTracks().length === 0) return null;

        elementTapContext = elementTapContext || new AudioContext();
        elementTapContext.resume().catch(() => {});

        releaseElementTap();
        elementTap = { el, media, stream, source: { context: elementTapContext, node: elementTapContext.createMediaStreamSource(stream) } };
        return elementTap.source;
    } catch (e) {
        reportError(`visualizer capture: ${e}`);
        return null;
    }
}

/// Stops a capture: its tracks are copies, so the element plays on.
function releaseElementTap() {
    if (!elementTap) return;

    try { elementTap.source.node.disconnect(); } catch { /* ignore */ }
    for (const track of elementTap.stream.getTracks()) { try { track.stop(); } catch { /* ignore */ } }
    elementTap = null;
}

/// A context that lived through a sleep can read 'running' and deliver silence, and a tap always
/// wins over the host's levels, so the visualizer would draw nothing for the rest of the night.
/// The tap is rebuilt on a fresh context, listening to the same element as before.
function rebuildElementTapAfterWake() {
    if (!elementTapContext) return;

    const tapped = elementTap ? elementTap.el : null;
    releaseElementTap();

    const dead = elementTapContext;
    elementTapContext = null;
    try { Promise.resolve(dead.close()).catch(() => {}); } catch { /* already closed */ }

    if (!tapped) return;
    if (tapped === current.el) retapVisualizer();
    else visualizer.setAudio(elementAudioSource(tapped));
}

/// Points the visualizer at whatever the room is hearing now. Asked on every change of that.
function retapVisualizer() {
    // A video is drawn muted and follows nothing it could hear.
    if (!visualizer.active || visualizer.video) return;

    visualizer.setAudio(stemMixer ? stemMixer.analysisSource() : elementAudioSource(current.el));
}

/// Dissolves picture and sound from the outgoing player to the incoming one.
function handOver(arriving) {
    if (incoming !== arriving) return;

    const leaving = current;
    incoming = null;
    current = arriving;
    outgoing = leaving;
    retapVisualizer();

    arriving.el.style.transition = `opacity ${CROSSFADE_MS}ms linear`;
    arriving.el.style.opacity = '1';
    leaving.el.style.transition = `opacity ${CROSSFADE_MS}ms linear`;
    leaving.el.style.opacity = '0';

    // Once dropped, the leaving element may already be carrying the next stream, so neither ramp
    // nor the retire may touch it again.
    const stillCrossfading = () => outgoing === leaving;

    Promise.all([
        rampVolume(arriving.el, 0, currentVolume, CROSSFADE_MS, stillCrossfading),
        rampVolume(leaving.el, currentVolume, 0, CROSSFADE_MS, stillCrossfading),
    ]).then(() => {
        if (outgoing === leaving) dropOutgoing();
    });
}

/// Moves an element's volume from one level to another, resolving false and leaving the level
/// where it got to as soon as stillCurrent() says the ramp has been superseded.
///
/// A timer, not rAF: rAF stops while the window is occluded, and a stop fade that never finishes
/// never stops the song.
function rampVolume(el, from, to, ms, stillCurrent) {
    return new Promise((resolve) => {
        const startedAt = performance.now();
        let timer = null;

        const step = () => {
            if (!stillCurrent()) {
                clearInterval(timer);
                resolve(false);
                return true;
            }

            const progress = ms > 0 ? Math.min(1, (performance.now() - startedAt) / ms) : 1;
            try { el.volume = from + (to - from) * progress; } catch { /* detached mid-ramp */ }

            if (progress < 1) return false;

            clearInterval(timer);
            resolve(true);
            return true;
        };

        if (!step()) timer = setInterval(step, VOLUME_RAMP_TICK_MS);
    });
}

/// Waits ms, resolving false early once stillCurrent() says the wait has been superseded.
/// A timer for the same reason rampVolume uses one.
function waitUnlessSuperseded(ms, stillCurrent) {
    return new Promise((resolve) => {
        const endsAt = performance.now() + ms;

        const timer = setInterval(() => {
            if (!stillCurrent()) { clearInterval(timer); resolve(false); return; }
            if (performance.now() >= endsAt) { clearInterval(timer); resolve(true); }
        }, VOLUME_RAMP_TICK_MS);
    });
}

/// Stops an element and lets go of its source, without touching whatever is playing.
function retire(el) {
    try { el.pause(); } catch { /* ignore */ }
    try { el.removeAttribute('src'); el.load(); } catch { /* ignore */ }
}

function destroyHls(instance) {
    if (!instance) return;

    try { instance.destroy(); } catch { /* ignore */ }
}

function detachStems() {
    if (!stemMixer) return;

    // Before the mix's nodes leave the graph under the tap.
    visualizer.setAudio(null);

    try { stemMixer.destroy(); } catch (e) { reportError(`stems: ${e}`); }
    stemMixer = null;
}

function teardown() {
    // Before the element is cleared: destroy() detaches the media it is driving.
    detachHls();
    detachStems();
    retire(current.el);
}

/// Puts the words back at full view at once, which a stop's fade leaves part way or gone.
function showWords() {
    for (const layer of songLayers) {
        layer.style.transition = 'none';
        layer.style.opacity = '1';
    }
}

/// Brings a player back to full view at the room's level, which a fade leaves part way.
function reveal(el) {
    el.style.transition = `opacity ${CROSSFADE_MS}ms linear`;
    el.style.opacity = '1';
    el.volume = currentVolume;
}

// Bumped on every (re)start, so a running fade knows not to tear down what just started.
let playbackGeneration = 0;

// Bumped by every transport command the host sends (load, play, pause, stop, seek), so a retry
// knows whether the host has moved on since the play it is retrying.
let transportMoves = 0;

// From the host's stop until its next play. The element runs on under the stop's fade, but
// it is no longer the program: the host may already have put the next one up (a still replacing a
// video ad), and a report of the old element playing, or of its end, would be taken as the new one's.
let hostStopped = false;

/// How long a refused play waits before its one retry: long enough for a stalled audio output or a
/// stream still opening to come right, short enough that the room hardly notices.
const PLAY_RETRY_MS = 1000;

/// Starts whatever holds the song. A start the engine refuses (a stream still opening, an audio
/// output that hasn't come up) used to leave the song silent while the host's console ran on; it is
/// tried once more after a moment, unless the host has moved the transport since or it has started.
function startPlayback(retries = 1) {
    const move = transportMoves;

    target().play().catch((e) => {
        reportError(`play: ${e}`);
        if (retries <= 0) return;

        setTimeout(() => {
            if (move !== transportMoves) return;

            const player = target();
            if (!player.paused && !player.ended) return;

            startPlayback(retries - 1);
        }, PLAY_RETRY_MS);
    });
}

async function fadeOutAndStop(fadeMs) {
    const generation = playbackGeneration;

    // A handover that hasn't swapped yet is silent now and would arrive at full volume mid-fade with
    // nothing ramping it. Dropped first, so there is one thing to fade and it is the thing being heard.
    cancelHandover();
    // A crossfade still bringing the current player up would pull against the fade.
    dropOutgoing();

    // Held locally rather than read each tick: a handover that swaps mid-fade would otherwise move
    // the ramp onto the element that just took the room over.
    const element = current.el;
    // A stem song is heard through the mixer, not the element, which sits idle and silent.
    const mixer = stemMixer;

    element.style.transition = `opacity ${fadeMs}ms linear`;
    element.style.opacity = '0';
    // The words are a stem song's whole picture, its element sitting empty, so they dim with the sound.
    for (const layer of songLayers) {
        layer.style.transition = `opacity ${fadeMs}ms linear`;
        layer.style.opacity = '0';
    }

    // The generation is checked inside the ramp, not only after it: a fade the host has already
    // superseded would otherwise go on pulling the volume down over the song that replaced it.
    const stillCurrent = () => generation === playbackGeneration;
    let completed;

    if (mixer) {
        mixer.fadeOut(fadeMs);
        completed = await waitUnlessSuperseded(fadeMs, stillCurrent);
    } else {
        completed = await rampVolume(element, element.volume, 0, fadeMs, stillCurrent);
    }

    // Superseded: the host started playing again during the fade, and the song that replaced this
    // one is using the element now. A ramp abandoned part way would leave it playing unheard.
    if (!completed) {
        element.volume = currentVolume;
        if (mixer && mixer === stemMixer) mixer.volume = currentVolume;
        return;
    }

    teardown();
    leadIn.cancel();
    visualizer.hide();
    visualizer.setAudio(null);
    cdgPicture.clear();
    releaseElementTap();
    reveal(current.el);
    // Cleared before it is shown again, or the frame the fade hid comes back for a moment.
    overlay.clear();
    showWords();
    screenChrome.songEnded();
    send({ type: 'state', position: 0, playing: false });
}

// The second channel, for break music and an ad's bed. It has no song position of its own.
let backgroundVolume = 1;
let backgroundGeneration = 0;
// Kept playing under a singer, unheard: every way the channel's level is set honors it until unmuted.
let backgroundMuted = false;
// The hls.js instance feeding the second channel. The host's beds (break music, an ad's sound) are
// HLS streams, and this engine has no native HLS: set as the src, they fail with no supported source.
let backgroundHls = null;

/// Whether a URL is an HLS playlist, which only hls.js can play here; a plain file the element opens itself.
function isHlsPlaylist(url) {
    return /\.m3u8(?:[?#]|$)/i.test(String(url));
}

function detachBackgroundHls() {
    destroyHls(backgroundHls);
    backgroundHls = null;
}

/// Starts the second channel on a stream. A bed that starts playing with a fade rises from silence
/// to the host's level over it; a stop or another track during the rise takes the channel over.
function loadBackground(url, autoplay, fadeInMs = 0) {
    backgroundGeneration++;
    const generation = backgroundGeneration;
    const rises = autoplay && fadeInMs > 0 && !backgroundMuted;

    // Before the element takes anything new: two streams must never feed it at once.
    detachBackgroundHls();
    background.volume = rises || backgroundMuted ? 0 : backgroundVolume;

    const start = () => {
        background.play().catch((e) => reportError(`bg play: ${e}`));
        if (rises) rampVolume(background, 0, backgroundVolume, fadeInMs, () => generation === backgroundGeneration);
    };

    if (!isHlsPlaylist(url)) {
        background.src = url;
        if (autoplay) start();
        return;
    }

    if (!window.Hls || !Hls.isSupported()) {
        reportError('background: this webview cannot run hls.js: no Media Source Extensions');
        return;
    }

    const instance = new Hls({ preferManagedMediaSource: false });
    backgroundHls = instance;

    instance.on(Hls.Events.ERROR, (_, data) => {
        if (!data.fatal) return;

        reportError(`background hls: ${data.details}`);
        detachBackgroundHls();
    });
    // As a song's: the element has nothing to play until the manifest is in, and the rise waits with it.
    if (autoplay) instance.on(Hls.Events.MANIFEST_PARSED, start);
    instance.loadSource(url);
    instance.attachMedia(background);
}

function teardownBackground() {
    // Before the element is cleared: destroy() detaches the media it is driving.
    detachBackgroundHls();
    try { background.pause(); } catch { /* ignore */ }
    try { background.removeAttribute('src'); background.load(); } catch { /* ignore */ }
}

/// Takes the second channel down to silence over the fade and keeps it playing, unheard; unmuted, it
/// comes back up to the host's level from wherever the track has got to. A newer level change takes
/// the channel over from a ramp still running.
function muteBackground(muted, fadeMs) {
    backgroundGeneration++;
    const generation = backgroundGeneration;
    backgroundMuted = muted;

    const target = muted ? 0 : backgroundVolume;
    if (fadeMs <= 0) {
        background.volume = target;
        return;
    }

    rampVolume(background, background.volume, target, fadeMs, () => generation === backgroundGeneration);
}

async function fadeOutBackground(fadeMs) {
    const generation = backgroundGeneration;

    if (fadeMs <= 0) {
        teardownBackground();
        return;
    }

    // Checked inside the ramp: a bed loaded or resumed during the fade would otherwise be pulled
    // down to nothing and left there.
    const completed = await rampVolume(
        background, background.volume, 0, fadeMs, () => generation === backgroundGeneration);

    // Superseded: a new bed started during the fade, so leave it alone.
    if (!completed) return;

    teardownBackground();
    background.volume = backgroundVolume;
}

// Debounced: a drag reports every frame.
let visualizerResize = 0;
window.addEventListener('resize', () => {
    clearTimeout(visualizerResize);
    visualizerResize = setTimeout(() => {
        visualizer.resize();
        cdgPicture.resize();
    }, VISUALIZER_RESIZE_SETTLE_MS);
});

function onLoad(message) {
    transportMoves++;
    playbackGeneration++;
    showWords();
    // The picture is left alone: whatever is up stays until the song plays (songDrawing), the venue's
    // picture or the placeholder when it has none. Showing the placeholder here flashed "KHost".
    // Where this stream sits in the song. A rebuild after a seek sends new values, and the
    // words are drawn against the song, so they have to move with it.
    songOffsetSeconds = message.songOffsetSeconds || 0;
    songRate = message.rate || 1;

    // A stream reopened under a running hold (a key change at the top) keeps the hold;
    // one opened part way in is a song already under way.
    if (songOffsetSeconds > 0 && !leadIn.active) leadIn.cancel();

    // Drawn on the clock below, so a seek or a rebuild's offset lands it where the sound is.
    showSongGraphics(message);

    // Stems arrive unmixed and are mixed here, so moving a voice later costs a gain rather
    // than a new encode. The stream URL is still sent beside them, and is what a page that
    // could not mix would have played instead.
    if (message.stems && message.stems.length > 0) {
        teardown();
        stemMixer = createStemMixer(message.stems, songOffsetSeconds, reportError, currentVolume, null, message.pieces || null,
            Number.isFinite(message.songVolume) ? message.songVolume : 100);
        retapVisualizer();
        return;
    }

    detachStems();
    load(message.url, message.pixelated === true, message.reload === true);
}

/// A load in a page that follows the room's playhead (the host display): set up as any load, but the
/// song is held by host-display.js's follower where an element or a mix would be, so the transport,
/// the lead-in and the song clock run on it unchanged, and nothing here makes a sound.
function onFollowedLoad(message) {
    transportMoves++;
    playbackGeneration++;
    showWords();
    songOffsetSeconds = message.songOffsetSeconds || 0;
    songRate = message.rate || 1;
    if (songOffsetSeconds > 0 && !leadIn.active) leadIn.cancel();
    showSongGraphics(message);

    teardown();
    stemMixer = hostDisplay.follow(message, songOffsetSeconds, songRate);
}

function onVisualizer(message) {
    // The venue's look while nothing plays is the chrome's, like the idle picture it stands in for.
    if (message.idle === true) {
        screenChrome.showIdleVisualizer(message);
        return;
    }

    // The card's visualization stays up until the loading song plays, unless the song draws its own.
    // The idle one the same.
    if (!screenChrome.songVisualizer(message.enabled === true)) return;

    if (message.enabled === true) {
        visualizer.setLook(message);
        // Tapped once it is up: an imported preset arrives after a fetch, and a tap is
        // asked for only while the visualizer is active.
        visualizer.show(message).then((up) => { if (up) retapVisualizer(); });
        loadVisualizerLevels(message.videoUrl ? null : message.levels);
        if (message.videoUrl) {
            visualizer.setAudio(null);
            releaseElementTap();
        }
        retapVisualizer();
    } else {
        visualizer.hide();
        visualizer.setAudio(null);
        loadVisualizerLevels(null);
        releaseElementTap();
    }
}

function onStemVolume(message) {
    // Silently doing nothing would look exactly like a mix that has stopped responding.
    if (!stemMixer) { reportError('stem-volume with no stems playing'); return; }

    const moved = stemMixer.setStemVolume(message.role, message.voice ?? null, message.volume || 0);
    if (moved === 0) reportError(`stem-volume for ${message.role} ${message.voice ?? ''}, which this song has none of`);
}

/// The whole song's level on the page's own mix. A stream has it baked in, so there is nothing
/// to move without stems; the host rebuilds the stream instead and never sends this for one.
function onSongVolume(message) {
    if (!stemMixer) { reportError('song-volume with no stems playing'); return; }

    stemMixer.setSongVolume(Number.isFinite(message.volume) ? message.volume : 100);
}

/// A cut the host switched mid-song (Beta: short mode): the mix keeps what is sounding and
/// reschedules the rest. The words that go with the new pieces follow as their own message.
function onShortPieces(message) {
    if (!stemMixer || !stemMixer.retime(message.pieces)) reportError('short-pieces with no short version playing');
}

function onTimedLyrics(message) {
    // The whole timing document, sent with the load rather than on the transport, and again
    // mid-song when the host changes how it adjusts them. Null clears it, which is what a
    // song with no words looks like. The hold is armed only ahead of a page, since with none
    // there is nothing to lead the singer in to; the play that starts it checks the song is
    // still at its top.
    words = receiveWords(words, message, leadIn);
    showLyrics(words.led);
    // The lyric bar's content: worked out from these words on the host, so it comes and goes with
    // them. The outro box waits for the last page to leave, so it never sits over words still up.
    const wordsUntilSeconds = lyricProgressWordsUntil(words.lyrics);
    screenLayout.setContent('lyric-progress', message.progress ? { ...message.progress, wordsUntilSeconds } : null);

    // The moments of the song: its intro runs to the first page, its outro from where the outro
    // box would come up. A song with no timed words has neither.
    const firstPageAt = introCardFirstPageAt(words.lyrics);
    screenLayout.setWords(firstPageAt === null ? null : {
        firstPageAt,
        outroFrom: lyricProgressOutroFrom({
            lastWordSeconds: message.progress ? message.progress.lastWordSeconds : undefined,
            wordsUntilSeconds,
        }),
    });
}

function onScreenTheme(message) {
    screenChrome.setScreenTheme(message);
    screenLayout.setTheme(message);
}

/// What one component shows. The lyric bar's content rides the words instead (onTimedLyrics), so
/// one song's bars can never sit over another's words; the host sends it null here.
function onScreenComponent(message) {
    if (message.key === 'lyric-progress') return;
    screenLayout.setContent(message.key, message.content ?? null);
}

function onPlay() {
    transportMoves++;
    playbackGeneration++;
    hostStopped = false;
    showWords();
    // Only over something loaded: a play with no stream or mix on the main channel (a plugin's pause
    // and play during a still ad) has nothing to draw, and taking the picture down left the room black.
    if (current.hls || stemMixer) screenChrome.songDrawing();
    // A fade leaves these mid-ramp. Left alone during a handover: the incoming player is
    // deliberately silent and invisible until it has sound to give.
    if (!incoming) reveal(current.el);
    if (stemMixer) stemMixer.volume = currentVolume;
    visualizer.freeze(false);

    if (leadIn.active) {
        leadIn.resume();
        return;
    }

    if (leadIn.armed && atSongStart()) {
        showLyrics(true);
        leadIn.start();
        reportState();
        return;
    }

    // Once only: a later resume from the top is not a song starting.
    leadIn.cancel();
    startPlayback();
}

function onPause() {
    transportMoves++;
    leadIn.pause();
    target().pause();
    visualizer.freeze(true);
}

function onStop(message) {
    transportMoves++;
    hostStopped = true;
    screenChrome.songStopping();
    // Paused rather than dropped: a play superseding the fade picks it back up, and a
    // fade that completes cancels it with everything else.
    leadIn.pause();
    fadeOutAndStop(Math.max(1, message.fadeMs || 0));
}

function onSeek(message) {
    transportMoves++;
    // The host chose a place in the song, so the rest of any hold goes and the song
    // starts there, running if the hold was.
    const holdWasRunning = leadIn.active && !leadIn.paused;
    leadIn.cancel();
    if (words.led) showLyrics(false);

    // Seeking within a stream the page already holds, rather than restarting an encode.
    try { target().currentTime = message.position || 0; } catch (e) { reportError(`seek: ${e}`); }

    if (holdWasRunning) startPlayback();
}

function onHostLost(message) {
    hostLost.hidden = message.lost !== true;
}

function onVolume(message) {
    currentVolume = Math.max(0, Math.min(1, message.value));
    // The level rides the whole mix, not one stem: it is the room's volume, and
    // the stems' own levels are what the host set them to against each other.
    if (stemMixer) stemMixer.volume = currentVolume;
    if (!incoming) current.el.volume = currentVolume;
}

function onShowImage(message) {
    screenChrome.showStill(message);
}

function onHideImage(message) {
    screenChrome.hideStill(message);
}

function onWindowState(message) {
    titleBar.applyState(message);
}

function onBgLoad(message) {
    loadBackground(message.url, message.autoplay === true, Math.max(0, message.fadeInMs || 0));
}

function onBgPlay() {
    backgroundGeneration++;
    background.volume = backgroundMuted ? 0 : backgroundVolume;
    background.play().catch((e) => reportError(`bg play: ${e}`));
}

function onBgPause() {
    background.pause();
}

function onBgStop(message) {
    backgroundGeneration++;
    backgroundMuted = false;
    fadeOutBackground(Math.max(0, message.fadeMs || 0));
}

function onBgVolume(message) {
    backgroundVolume = Math.max(0, Math.min(1, message.value));
    if (!backgroundMuted) background.volume = backgroundVolume;
}

function onBgMute(message) {
    muteBackground(message.muted === true, Math.max(0, message.fadeMs || 0));
}

const commandHandlers = {
    'load': onLoad,
    'visualizer': onVisualizer,
    'stem-volume': onStemVolume,
    'song-volume': onSongVolume,
    'short-pieces': onShortPieces,
    'timed-lyrics': onTimedLyrics,
    'play': onPlay,
    'pause': onPause,
    'stop': onStop,
    'seek': onSeek,
    'hostLost': onHostLost,
    'volume': onVolume,
    'show-image': onShowImage,
    'window-state': onWindowState,
    'hide-image': onHideImage,
    'screen-theme': onScreenTheme,
    'next-singer': screenChrome.showNextSinger,
    'hide-next-singer': screenChrome.clearNextSinger,
    'screen-layout': screenLayout.setLayout,
    'screen-component': onScreenComponent,
    'screen-state': screenLayout.setState,
    'bg-load': onBgLoad,
    'bg-play': onBgPlay,
    'bg-pause': onBgPause,
    'bg-stop': onBgStop,
    'bg-volume': onBgVolume,
    'bg-mute': onBgMute,
    'system-audio': systemAudio.setAvailable,
    'system-audio-chunk': systemAudio.receive,
};

// The host display holds each song in a follower of the room's playhead, and shows the song's own
// picture only while there are no words to draw.
if (screenOptions.followPlayhead) {
    commandHandlers['load'] = onFollowedLoad;
    commandHandlers['timed-lyrics'] = (message) => {
        onTimedLyrics(message);
        hostDisplay.words(message.lyrics);
    };
}

// What the page was built without takes no command (screen-options.js).
applyScreenOptions(commandHandlers, screenOptions);

function handleCommand(raw) {
    let message;
    try { message = JSON.parse(raw); } catch { return; }

    // Taking the screen back: a new song loading, whose play takes the card down (songDrawing), so the
    // room goes from card to song with nothing between. Not a resume, nor the same song opened again (a
    // key change, a play during a stop's fade): the host still has the card up then. Not a stop or a
    // picture either: the host announces in the outro and the venue's picture comes back under the
    // card; it says so outright to take the card down (hide-next-singer), and an ad still is preceded
    // by that. Never a component's content.
    if (message.type === 'load' && message.reload !== true) screenChrome.songLoading();

    // Own keys only: a type such as 'constructor' would otherwise reach Object.prototype.
    if (Object.prototype.hasOwnProperty.call(commandHandlers, message.type)) commandHandlers[message.type](message);
}

// Full screen has no window controls to reach, so the picture itself takes these. The drag strip
// along the top stops its own double-click, which maximizes instead.
if (screenOptions.windowControls) {
    document.addEventListener('dblclick', () => send({ type: 'toggle-fullscreen' }));
    window.addEventListener('keydown', (e) => {
        if (e.key === 'Escape') send({ type: 'exit-fullscreen' });
    });
}

videos.forEach((v) => {
    // A capture has an audio track only once the element is playing something.
    v.addEventListener('playing', () => { if (v === current.el && !stemMixer) retapVisualizer(); });
    // Only from the player the room is hearing: the outgoing one runs out during a handover, and
    // that would retire the singer on the strength of a stream nobody is listening to any more.
    // Nor from one the host has stopped, running out under the stop's fade.
    v.addEventListener('ended', () => {
        if (v === current.el && !hostStopped) send({ type: 'ended', position: v.currentTime, sampledAtEpochMs: Date.now() });
    });
    v.addEventListener('error', () => {
        if (v !== current.el) return;

        const error = v.error;
        if (error) reportError(`media error ${error.code}`);
    });
});

// Its own message, never 'ended': the host runs the singer's performance off that one, and a bed
// track finishing must not retire the song on screen.
background.addEventListener('ended', () => send({ type: 'bg-ended' }));
still.addEventListener('error', () => reportError('still image failed to load'));

background.addEventListener('error', () => {
    const error = background.error;
    if (error) reportError(`background media error ${error.code}`);
});

/// A context that lived through a sleep can keep its clock running and play nothing, so a stem
/// mix is rebuilt on a fresh one. An element's stream is left alone (each load gets its own); only
/// the visualizer's tap on it is rebuilt (rebuildElementTapAfterWake).
async function rebuildStemsAfterWake() {
    const old = stemMixer;
    const create = (stems, buffers, pieces, songVolume) => createStemMixer(stems, songOffsetSeconds, reportError, currentVolume, buffers, pieces, songVolume);

    try {
        const rebuilt = await rebuildStemMixer(old, create, () => stemMixer === old);
        if (!rebuilt) return;

        stemMixer = rebuilt.mixer;
        retapVisualizer();
        if (rebuilt.playing) await stemMixer.play();

        send({
            type: 'audio-rebuilt',
            position: rebuilt.position,
            playing: rebuilt.playing,
            audioState: stemMixer.audioState,
        });
    } catch (e) {
        reportError(`stems after wake: ${e}`);
    }
}

const watchForWake = createWakeWatch((asleepMs) => {
    send({
        type: 'wake',
        asleepSeconds: Math.round(asleepMs / 1000),
        holding: stemMixer ? 'stems' : current.hls ? 'stream' : 'nothing',
    });

    rebuildElementTapAfterWake();
    systemAudio.rebuildAfterWake();
    if (stemMixer) rebuildStemsAfterWake();
});

// A stem mix has no element to fire 'ended', so it is told once per run to its end: the host
// otherwise waits on a clock that a mix sitting past its last sample never corrects.
let stemEndReported = null;

function reportStemEnd() {
    // A mix the host has stopped is fading out, not running to its end.
    if (!stemMixer || hostStopped) return;

    if (!stemMixer.ended) {
        if (stemEndReported === stemMixer) stemEndReported = null;
        return;
    }

    if (stemEndReported === stemMixer) return;
    stemEndReported = stemMixer;
    send({ type: 'ended', position: stemMixer.currentTime, sampledAtEpochMs: Date.now() });
}

// The host polls nothing; position reaches it only through these reports. A page that reports to
// nobody (the host display) has none to make, and holds no sound a wake could have killed.
if (screenOptions.reports) {
    setInterval(() => {
        watchForWake();
        reportStemEnd();
        reportState();
    }, STATE_REPORT_MS);
}

function reportState() {
    // The engine when it holds the song: reporting the idle video element's zero would move the
    // host's playhead back to the start of a song that is still playing.
    const player = target();

    // A hold is the song at zero, playing: the host's playhead sits at the start rather than
    // running on through the hold and jumping back when the song starts. Stopped, nothing is held.
    const holding = leadIn.active && !hostStopped;

    send({
        type: 'state',
        position: holding ? 0 : Number.isFinite(player.currentTime) ? player.currentTime : 0,
        // Stopped by the host, the element fading out is not playing whatever it is still doing.
        playing: hostStopped ? false
            : holding ? !leadIn.paused : !player.paused && !player.ended && player.readyState > 2,
        // Said outright rather than left to the zero: the host freezes its clock on it.
        holding,
        // Sample time, not send time: guessed latency would bias the host's playhead forever.
        sampledAtEpochMs: Date.now(),
        rate: player.playbackRate,
        readyState: player.readyState,
        // A stem mix's context state; undefined for an element, so it drops out of the JSON.
        audioState: player.audioState,
    });
}

if (window.khostScreen) window.khostScreen.receive(handleCommand);

// A preview (the venue editor's) drives the same page: it holds the clock for a moment of the night
// and reads the layout back, so it is handed the parts it needs once they exist.
if (typeof screenPreview !== 'undefined') {
    screenPreview.attach({ layout: screenLayout, clearNextSinger: screenChrome.clearNextSinger });
}

// Whether this engine decodes only royalty-free formats: stock Chromium (Riftway without its codec
// runtime) has no H.264 or AAC, so the host must send VP9 and Opus instead.
function decodesOnlyOpenCodecs() {
    const probe = window.MediaSource && MediaSource.isTypeSupported;
    return probe ? !MediaSource.isTypeSupported('video/mp4; codecs="avc1.4d401f,mp4a.40.2"') : false;
}

// Last line on purpose: until this arrives the host doesn't know the screen exists, so no command
// reaches a page whose handlers are not wired up yet.
send({ type: 'ready', openCodecsOnly: decodesOnlyOpenCodecs() });
