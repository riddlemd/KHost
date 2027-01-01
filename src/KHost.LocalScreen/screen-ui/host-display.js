// The host display (issue 37): the screen page in a square of the console's Now Playing panel, built
// with ScreenPageOptions.HostDisplay (ScreenPage.Build inlines this before player.js, in place of a
// host bridge). No host is behind it and it is never a screen: the host's feed (/host-display/feed,
// same origin) hands it a copy of every page message the room's screen is sent, plus the room screen's
// own playback reports as 'playhead' messages, and nothing here ever answers.
//
// What it shows is what the options leave on: the words alone for a song with timed lyrics, a CD+G
// drawn from the disc's bytes when the load names them, otherwise the song's own picture, muted. Its
// song clock is a follower standing where the song's element would (player.js onFollowedLoad): it runs
// on this page's clock while the host says play, and jumps to the room's playhead whenever the two are
// more than HOST_DISPLAY_RESYNC_SECONDS apart. A muted copy of the video plays freely and is sought
// back to the playhead on the same threshold.
//
// It rests while it cannot be seen: the console window hidden or minimized (document.visibilityState,
// which an iframe shares with the window), the square off screen (an IntersectionObserver: another
// console page, the panel scrolled or cut off), or the console saying so (a 'view' post from its own
// watch on the frame). Resting, no frame is drawn (requestAnimationFrame callbacks wait) and no video
// is decoded (hls.js destroyed); on return the drawing reads the clock where the room is now and the
// video is attached again at the playhead.
//
// Posted by the console (its window is this frame's parent), marked `khostHostDisplay`:
//   {khostHostDisplay:'view', visible}   whether the console can see the square
// Extra feed messages, handled here and never handed to player.js:
//   {type:'playhead', position, playing, holding, sampledAtEpochMs}   the room screen's report
//   {type:'host-display', screenConnected}                             whether a Local Display is up

/// How far the followed clock (and a muted video copy) may drift from the room's playhead before it is
/// moved there. Under it, it plays freely: a seek per report would stutter the words.
const HOST_DISPLAY_RESYNC_SECONDS = 0.25;

/// How often a muted video copy is held to the playhead.
const HOST_DISPLAY_SYNC_MS = 250;

/// Where the host's feed is served, on the page's own origin.
const HOST_DISPLAY_FEED_PATH = '/host-display/feed';

/// What the square says while nothing plays: with a Local Display up, and without one.
const HOST_DISPLAY_IDLE_TEXT = 'Lyrics appear here';
const HOST_DISPLAY_NO_SCREEN_TEXT = 'Lyrics follow the Local Display';

/// Only the host display's own look: no window to move, nothing of the room's picture but the song.
const HOST_DISPLAY_STYLE = `
.kh-titlebar, .kh-resize-edge, #still, #nextSinger, #hostlost, #video-b { display: none !important; }
#placeholder { box-sizing: border-box; padding: 8vmin; color: #6a6a72; font: 600 9vmin/1.25 system-ui, -apple-system, "Segoe UI", sans-serif; text-align: center; }
`;

/// Stands in for the song's element in a page that follows the room's playhead: shaped like one (and
/// like a stem mix: play, pause, currentTime in the stream's seconds, paused, ended, readyState,
/// fadeOut, destroy), so player.js's transport, lead-in and song clock run on it unchanged. It has no
/// sound and no picture.
///  - offsetSeconds, rate: where the stream's zero sits in the song and how fast it runs, from the load.
///  - now: the page's clock in epoch milliseconds, the same clock the room's reports are stamped in.
///  - onMoved: told of every local move (play, pause, seek, destroy), so the video copy can follow.
function createPlayheadFollower({
    offsetSeconds = 0,
    rate = 1,
    now = () => Date.now(),
    resyncSeconds = HOST_DISPLAY_RESYNC_SECONDS,
    onMoved = () => {},
} = {}) {
    let anchorSong = offsetSeconds;
    let anchorAt = now();
    let playing = false;
    let played = false;
    let destroyed = false;

    // The last move made here. A report sampled before it describes the program as it was before the
    // host's command (the host reports at once after each command, from the room's last sample), so it
    // would pull the clock back to where the song was. None yet: the feed hands on only reports of the
    // stream now loaded, and the one it replays to a page joining mid-song comes before the play.
    let movedAt = -Infinity;

    // Set by a local play or seek: the room takes a moment to start where this page starts at once, so
    // the first report of the room under way after it places the clock outright, however close it is.
    let placeNext = false;

    function songTime() {
        return anchorSong + (playing ? ((now() - anchorAt) / 1000) * rate : 0);
    }

    function anchor(song) {
        anchorSong = song;
        anchorAt = now();
    }

    function moved() {
        movedAt = now();
        placeNext = true;
        onMoved();
    }

    return {
        /// In the stream's seconds, as an element's: player.js adds the offset and rate back itself.
        get currentTime() { return (songTime() - offsetSeconds) / rate; },
        /// A host's seek within the stream.
        set currentTime(streamSeconds) {
            anchor(offsetSeconds + (Number(streamSeconds) || 0) * rate);
            moved();
        },
        get paused() { return !playing; },
        get ended() { return false; },
        get readyState() { return 4; },
        get playbackRate() { return 1; },
        // Set by player.js on a play or a reveal, as it sets a mix's; there is nothing to hear.
        volume: 0,
        play() {
            if (!destroyed && !playing) {
                anchor(songTime());
                playing = true;
                played = true;
                moved();
            }
            return Promise.resolve();
        },
        pause() {
            if (!playing) return;
            anchor(songTime());
            playing = false;
            moved();
        },
        fadeOut() {},
        destroy() {
            if (destroyed) return;
            anchor(songTime());
            playing = false;
            destroyed = true;
            onMoved();
        },

        /// A report from the room: where its song was when it sampled. Moves this clock there when the
        /// two are more than the threshold apart, or outright for the first report of the room under way
        /// after a play or seek here; true when it did. A report from before the last move here, or one
        /// holding the song at its top (the page's own lead-in runs that), is passed over.
        follow(report) {
            if (destroyed || !report) return false;
            const sampledAt = Number(report.sampledAtEpochMs);
            const position = Number(report.position);
            if (!Number.isFinite(sampledAt) || !Number.isFinite(position)) return false;
            if (sampledAt < movedAt || report.holding === true) return false;

            const target = position + (report.playing === true ? (Math.max(0, now() - sampledAt) / 1000) * rate : 0);
            // A room still starting (not yet playing while this page plays) does not settle the place.
            const places = placeNext && (report.playing === true || !playing);
            if (!places && Math.abs(target - songTime()) <= resyncSeconds) return false;

            if (places) placeNext = false;
            anchor(target);
            return true;
        },

        /// Where the song is now, in its own seconds.
        songTime,
        get playing() { return playing; },
        get played() { return played; },
        get destroyed() { return destroyed; },
        get offsetSeconds() { return offsetSeconds; },
        get rate() { return rate; },
    };
}

/// A muted copy of the song's own picture, decoded only while attached: it plays freely and is sought
/// back to the followed clock whenever the two drift more than the threshold apart.
///  - el: the video element (muted here, whatever else touched it).
///  - follower: the song's clock (createPlayheadFollower).
///  - url, pixelated: from the load; a CD+G stream is scaled unsmoothed.
function createVideoMirror({ el, follower, url, pixelated = false, Hls, resyncSeconds = HOST_DISPLAY_RESYNC_SECONDS, reportError = () => {} }) {
    let hls = null;

    /// Where the element should be, in the stream's seconds.
    function wanted() {
        return Math.max(0, (follower.songTime() - follower.offsetSeconds) / follower.rate);
    }

    function sync() {
        if (!hls) return false;

        let sought = false;
        // Compared in song seconds, where the threshold is measured.
        if (el.readyState >= 1 && Math.abs(el.currentTime - wanted()) * follower.rate > resyncSeconds) {
            try { el.currentTime = wanted(); sought = true; } catch (e) { reportError(`host display seek: ${e}`); }
        }

        if (follower.playing && el.paused) el.play().catch(() => {});
        else if (!follower.playing && !el.paused) el.pause();
        return sought;
    }

    return {
        attach() {
            if (hls || !url) return;
            if (!Hls || !Hls.isSupported()) { reportError('host display: this webview cannot run hls.js'); return; }

            el.muted = true;
            el.defaultMuted = true;
            el.classList.toggle('video--pixelated', pixelated === true);
            el.style.opacity = '1';
            el.hidden = false;

            const instance = new Hls({ preferManagedMediaSource: false });
            hls = instance;
            instance.on(Hls.Events.ERROR, (_, data) => {
                if (!data.fatal || instance !== hls) return;
                reportError(`host display hls: ${data.details}`);
            });
            // At the playhead once there is something to seek in, then on its own.
            instance.on(Hls.Events.MANIFEST_PARSED, () => {
                if (instance !== hls) return;
                try { el.currentTime = wanted(); } catch { /* not seekable yet; sync catches up */ }
                sync();
            });
            instance.loadSource(url);
            instance.attachMedia(el);
        },

        detach() {
            if (!hls) return;
            const instance = hls;
            hls = null;
            try { instance.destroy(); } catch { /* ignore */ }
            try { el.pause(); } catch { /* ignore */ }
            try { el.removeAttribute('src'); el.load(); } catch { /* ignore */ }
        },

        sync,
        get attached() { return hls !== null; },
    };
}

/// Whether the page can be seen: its document visible (an iframe shares its window's), its root on
/// screen (an IntersectionObserver against the top window's viewport, so a frame scrolled away, cut
/// off, display:none or gone from the console's page all count as out of view), and the console not
/// saying otherwise. onChange(visible) runs on every change of the answer.
function createViewWatch({ doc, target, IntersectionObserverCtor, onChange = () => {} }) {
    let documentVisible = doc.visibilityState !== 'hidden';
    let onScreen = true;
    let consoleVisible = true;
    let last = null;

    const visible = () => documentVisible && onScreen && consoleVisible;

    function changed() {
        const now = visible();
        if (now === last) return;
        last = now;
        onChange(now);
    }

    doc.addEventListener('visibilitychange', () => {
        documentVisible = doc.visibilityState !== 'hidden';
        changed();
    });

    if (IntersectionObserverCtor && target) {
        const observer = new IntersectionObserverCtor((entries) => {
            const latest = entries[entries.length - 1];
            if (!latest) return;
            onScreen = latest.isIntersecting === true;
            changed();
        }, { threshold: 0 });
        observer.observe(target);
    }

    last = visible();

    return {
        get visible() { return visible(); },
        /// The console's own word on the frame (its window, its watch on the frame's element).
        setConsoleVisible(on) {
            consoleVisible = on === true;
            changed();
        },
    };
}

/// Holds every requestAnimationFrame callback back while closed and hands them to the real one on
/// opening, so no loop on the page draws a frame while it rests. Ids stay valid across the wait: a loop
/// that cancels its frame (the lyrics overlay keeps its id to know whether one is pending) cancels the
/// parked callback, or the real frame it became.
function createFrameGate(win) {
    const request = win.requestAnimationFrame ? win.requestAnimationFrame.bind(win) : (f) => setTimeout(f, 16);
    const cancel = win.cancelAnimationFrame ? win.cancelAnimationFrame.bind(win) : (id) => clearTimeout(id);

    let open = true;
    let nextId = 1;
    // Our id -> { callback, real } (real: the browser's id once handed on, or null while parked).
    const frames = new Map();

    function handOn(id, entry) {
        entry.real = request((time) => {
            frames.delete(id);
            entry.callback(time);
        });
    }

    win.requestAnimationFrame = (callback) => {
        const id = nextId++;
        const entry = { callback, real: null };
        frames.set(id, entry);
        if (open) handOn(id, entry);
        return id;
    };

    win.cancelAnimationFrame = (id) => {
        const entry = frames.get(id);
        if (!entry) return;
        frames.delete(id);
        if (entry.real !== null) cancel(entry.real);
    };

    return {
        get open() { return open; },
        get parked() { let n = 0; for (const entry of frames.values()) if (entry.real === null) n++; return n; },
        /// Stops handing frames on; those already asked for are taken back.
        hold() {
            if (!open) return;
            open = false;
            // Frames already asked for are taken back, so not even the next one is drawn.
            for (const entry of frames.values()) {
                if (entry.real === null) continue;
                cancel(entry.real);
                entry.real = null;
            }
        },
        /// Hands on every callback that waited, and every one from now on.
        release() {
            if (open) return;
            open = true;
            for (const [id, entry] of frames) if (entry.real === null) handOn(id, entry);
        },
    };
}

/// The host display itself: the feed's bridge, the followed song and its muted picture, and resting
/// out of view.
///  - win, doc: the page's window and document (messages, visibility, the idle text).
///  - options: the page's screenOptions (video, cdgDrawing, restWhenHidden).
///  - openFeed: (onMessage) => void, the host's feed (an EventSource in the page).
///  - video: the element a muted copy plays in.
function createHostDisplay({
    win = window,
    doc = document,
    options = screenOptions,
    openFeed = (onMessage) => {
        const source = new EventSource(HOST_DISPLAY_FEED_PATH);
        source.onmessage = (event) => onMessage(event.data);
    },
    video = doc.getElementById('video'),
    placeholder = doc.getElementById('placeholder'),
    Hls: HlsCtor = win.Hls,
    IntersectionObserverCtor = win.IntersectionObserver,
    now = () => Date.now(),
    setInterval: every = (fn, ms) => setInterval(fn, ms),
    reportError = () => {},
} = {}) {
    let receiver = null;
    const queue = [];

    let follower = null;
    let mirror = null;
    let song = null;
    let words = false;

    const gate = options.restWhenHidden ? createFrameGate(win) : null;
    let inView = true;

    if (doc.head && doc.createElement) {
        const style = doc.createElement('style');
        style.textContent = HOST_DISPLAY_STYLE;
        doc.head.appendChild(style);
    }
    if (placeholder) placeholder.textContent = HOST_DISPLAY_NO_SCREEN_TEXT;

    /// Whether the song's own picture is what the square shows: a stream with nothing else to draw
    /// (no words, no disc drawn here, no stems), once the host has played it, while it can be seen.
    function wantsVideo() {
        return options.video === true && inView && mirror !== null && follower !== null && !follower.destroyed
            && follower.played && !words;
    }

    function update() {
        if (!mirror) return;
        if (wantsVideo()) {
            mirror.attach();
            mirror.sync();
        } else {
            mirror.detach();
        }
    }

    function setInView(visible) {
        inView = visible;
        if (gate) {
            if (visible) gate.release();
            else gate.hold();
        }
        update();
    }

    const watch = options.restWhenHidden
        ? createViewWatch({ doc, target: doc.documentElement, IntersectionObserverCtor, onChange: setInView })
        : null;
    if (watch) setInView(watch.visible);

    every(() => { if (mirror && mirror.attached) mirror.sync(); }, HOST_DISPLAY_SYNC_MS);

    function deliver(raw) {
        let message;
        try { message = JSON.parse(raw); } catch { return; }
        if (!message || typeof message.type !== 'string') return;

        if (message.type === 'playhead') { playhead(message); return; }
        if (message.type === 'host-display') {
            if (placeholder) placeholder.textContent = message.screenConnected === true ? HOST_DISPLAY_IDLE_TEXT : HOST_DISPLAY_NO_SCREEN_TEXT;
            return;
        }

        if (!receiver) { queue.push(raw); return; }
        receiver(raw);
    }

    function playhead(report) {
        if (follower && follower.follow(report) && mirror) mirror.sync();
    }

    win.addEventListener('message', (event) => {
        // Only the console that holds the square speaks to it.
        if (win.parent && event.source !== win.parent) return;
        const data = event.data;
        if (!data || typeof data !== 'object' || data.khostHostDisplay !== 'view') return;
        if (watch) watch.setConsoleVisible(data.visible === true);
    });

    openFeed(deliver);

    return {
        /// Stands in for the screen app's bridge: it receives the feed and sends nowhere, ever.
        bridge: {
            send() {},
            receive(callback) {
                receiver = callback;
                while (queue.length > 0) receiver(queue.shift());
            },
        },

        /// A load: the song is held by a follower (player.js keeps it where an element or a mix would
        /// be), with a muted copy of its picture ready for when nothing else is drawn.
        follow(message, offsetSeconds, rate) {
            if (mirror) mirror.detach();
            mirror = null;

            const created = createPlayheadFollower({ offsetSeconds, rate, now, onMoved: () => update() });
            follower = created;
            song = message;

            // A stems song has no picture, and a stream beside graphics drawn from their bytes is the
            // song's sound alone: the picture, if any, is the disc drawn on the clock.
            const hasStems = Array.isArray(message.stems) && message.stems.length > 0;
            const hasGraphics = !!(message.graphics && message.graphics.url);
            if (message.url && !hasStems && !hasGraphics) {
                mirror = createVideoMirror({ el: video, follower: created, url: message.url, pixelated: message.pixelated === true, Hls: HlsCtor, reportError });
            }

            return created;
        },

        /// The song's words came (or went): a song with words shows them, not its picture.
        words(lyrics) {
            words = !!(lyrics && Array.isArray(lyrics.pages) && lyrics.pages.length > 0);
            update();
        },

        playhead,
        setInView,
        get inView() { return inView; },
        get follower() { return follower; },
        get mirror() { return mirror; },
        get song() { return song; },
        get gate() { return gate; },
        get watch() { return watch; },
    };
}

// The page's bridge, before player.js looks for one.
const hostDisplay = createHostDisplay({ reportError: (message) => console.warn(message) });
window.khostScreen = hostDisplay.bridge;
