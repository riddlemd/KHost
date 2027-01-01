// What this page was built with. ScreenPage.Build writes the C# ScreenPageOptions into the page as
// window.khostScreenOptions, and this reads it once, as the page loads: player.js builds and wires only
// the parts it leaves on. Every screen is this one page with some parts off, never a page of its own:
// the room's screen (everything), the venue editor's preview (the same, driven by the console) and the
// host display in Now Playing (words or the song's own picture, silent, following the room's playhead).
// A page with no block is the room's screen, exactly as it was before there were options.

/// The room's screen: every part on. A key the block leaves out, or gives as anything but true or
/// false, keeps this value.
const SCREEN_OPTION_DEFAULTS = Object.freeze({
    // The visualizer under a song's words, and the idle look while nothing plays.
    visualizer: true,
    // The rows around the words: marquee, up next, QR code, logos, song and singer, the lyric bar.
    layout: true,
    // The card heading a song's words with its title and singer.
    introCard: true,
    // The venue's picture, ad stills and the "Up next" card.
    stills: true,
    // Any sound at all: the song (a stems song mixed here), a bed or an ad's sound, the computer's
    // sound. Off, every element is muted and no audio command is taken.
    sound: true,
    // The song's own picture.
    video: true,
    // A CD+G drawn from the disc's bytes when the load names them.
    cdgDrawing: true,
    // The drawn title bar and edges, double-click and Escape for full screen.
    windowControls: true,
    // Playback reports, a song's end, errors and "ready" back to whatever drives the page.
    reports: true,
    // The song's clock follows the room screen's playhead (host-display.js) instead of an element here.
    followPlayhead: false,
    // No drawing and no decoding while the page cannot be seen; back at the playhead on return.
    restWhenHidden: false,
});

/// The options a page runs with, from the block Build wrote (or nothing). Frozen: read once.
function readScreenOptions(block) {
    const options = { ...SCREEN_OPTION_DEFAULTS };
    if (block && typeof block === 'object') {
        for (const key of Object.keys(SCREEN_OPTION_DEFAULTS)) {
            if (typeof block[key] === 'boolean') options[key] = block[key];
        }
    }

    // A page following another's playhead never makes a sound or a report of its own, whatever a
    // hand-made block says (ScreenPageOptions.Validate holds the C# side to the same).
    if (options.followPlayhead) {
        options.sound = false;
        options.reports = false;
    }

    return Object.freeze(options);
}

/// The page commands a part that is off would act on. player.js drops them from its router, so no
/// handler of a part left off ever runs.
function screenOptionsIgnoredCommands(options) {
    const ignored = [];
    if (!options.visualizer) ignored.push('visualizer');
    if (!options.layout) ignored.push('screen-layout', 'screen-component', 'screen-state');
    if (!options.stills) ignored.push('show-image', 'hide-image', 'next-singer', 'hide-next-singer');
    if (!options.sound) {
        // A stems song is never mixed without sound, so nothing is there to move or retime.
        ignored.push('volume', 'song-volume', 'stem-volume', 'short-pieces',
            'bg-load', 'bg-play', 'bg-pause', 'bg-stop', 'bg-volume', 'bg-mute',
            'system-audio', 'system-audio-chunk');
    }
    if (!options.windowControls) ignored.push('window-state');
    return ignored;
}

/// Drops the handlers of every part the options leave off, in place.
function applyScreenOptions(handlers, options) {
    for (const type of screenOptionsIgnoredCommands(options)) delete handlers[type];
    return handlers;
}

/// A page without sound has nothing that can be heard: each element muted for good (player.js sets
/// volumes on a reveal, never `muted`). A page without the song's picture keeps it out of sight.
function silenceMediaElements(options, elements) {
    for (const el of elements) {
        if (!el) continue;
        if (!options.sound) {
            el.muted = true;
            el.defaultMuted = true;
        }
        if (!options.video) el.hidden = true;
    }
}

/// Stands in for the visualizer in a page built without it: no engine, no canvas context, no frames.
function createInertVisualizer() {
    return {
        get active() { return false; },
        get video() { return null; },
        setAudio() {},
        setLevels() {},
        setLook() {},
        show() { return Promise.resolve(false); },
        hide() {},
        freeze() {},
        resize() {},
    };
}

/// Stands in for the intro card in a page built without it.
function createInertIntroCard() {
    return { set() {} };
}

/// Stands in for the CD+G picture in a page built without it.
function createInertCdgPicture() {
    return {
        show() { return Promise.resolve(false); },
        clear() {},
        resize() {},
        drawNow() { return false; },
        get active() { return false; },
        get url() { return null; },
        get decoder() { return null; },
    };
}

const screenOptions = readScreenOptions(typeof window === 'undefined' ? undefined : window.khostScreenOptions);
