'use strict';

// The host display (host-display.js): the screen page in Now Playing's square, following the room's
// screen without being one. Its followed clock and the threshold it resyncs on, the muted video copy,
// resting out of view (visibility, intersection, the console's word), the frames it holds back, the
// feed's bridge that never answers, and a CD+G drawn on the followed clock. Loaded into the page's own
// context with the bootstrap (the last lines, which open an EventSource) left off.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadScreen, plain } = require('./load-screen.js');
const { createFakeHls } = require('./fake-hls.js');
const discs = require('./cdg-discs.js');

const source = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'host-display.js'), 'utf8');
const bootstrap = source.indexOf("// The page's bridge, before player.js looks for one.");

function page() {
    if (bootstrap < 0) throw new Error('the bootstrap is no longer marked in host-display.js');
    const screen = loadScreen();
    vm.runInContext(source.slice(0, bootstrap), screen, { filename: 'host-display.js' });
    return screen;
}

/// A clock the test moves, in epoch milliseconds.
function clock(start = 1_000_000) {
    const c = { t: start };
    c.now = () => c.t;
    c.advance = (ms) => { c.t += ms; };
    return c;
}

function fakeVideo() {
    const attrs = {};
    return {
        muted: false, defaultMuted: false, hidden: false, paused: true, readyState: 0, currentTime: 0, seeks: 0, plays: 0,
        style: {}, classList: { toggled: {}, toggle(name, on) { this.toggled[name] = on; } },
        play() { this.paused = false; this.plays++; return Promise.resolve(); },
        pause() { this.paused = true; },
        removeAttribute(name) { delete attrs[name]; },
        load() { this.readyState = 0; },
    };
}

/// A window and document enough for the host display: visibility, messages from a parent, frames.
function fakeWindow() {
    const listeners = {};
    const docListeners = {};
    const frames = [];
    const parent = { posted: [], postMessage(m) { this.posted.push(m); } };
    let nextFrame = 1;
    const win = {
        parent,
        listeners,
        requestAnimationFrame(f) { const id = nextFrame++; frames.push({ id, f }); return id; },
        cancelAnimationFrame(id) { const i = frames.findIndex((x) => x.id === id); if (i >= 0) frames.splice(i, 1); },
        addEventListener(type, fn) { (listeners[type] ||= []).push(fn); },
        post(data, from = parent) { for (const fn of listeners.message || []) fn({ source: from, data }); },
        runFrames() { const due = frames.splice(0); for (const { f } of due) f(0); return due.length; },
        frames,
    };
    const placeholder = { textContent: 'KHost' };
    const doc = {
        visibilityState: 'visible',
        documentElement: {},
        addEventListener(type, fn) { (docListeners[type] ||= []).push(fn); },
        setVisibility(state) { this.visibilityState = state; for (const fn of docListeners.visibilitychange || []) fn(); },
        getElementById: () => null,
    };
    return { win, doc, parent, placeholder };
}

/// An IntersectionObserver the test drives.
function fakeObservers() {
    const made = [];
    class FakeObserver {
        constructor(callback) { this.callback = callback; this.targets = []; made.push(this); }
        observe(target) { this.targets.push(target); }
        disconnect() {}
        report(isIntersecting) { this.callback([{ isIntersecting }]); }
    }
    return { FakeObserver, made };
}

const hostOptions = (screen) => screen.readScreenOptions({
    visualizer: false, layout: false, introCard: false, stills: false, sound: false, video: true,
    cdgDrawing: true, windowControls: false, reports: false, followPlayhead: true, restWhenHidden: true,
});

/// A host display over fakes, its feed a function the test calls.
function display({ restWhenHidden = true } = {}) {
    const screen = page();
    const c = clock();
    const { win, doc, parent, placeholder } = fakeWindow();
    const { FakeObserver, made } = fakeObservers();
    const hls = createFakeHls({ manifestOnAttach: true });
    const video = fakeVideo();
    const timers = [];
    let feed = null;
    const options = restWhenHidden ? hostOptions(screen) : screen.readScreenOptions({ followPlayhead: true, video: true });
    const host = screen.createHostDisplay({
        win, doc, options,
        openFeed: (onMessage) => { feed = onMessage; },
        video, placeholder,
        Hls: hls.Hls,
        IntersectionObserverCtor: FakeObserver,
        now: c.now,
        setInterval: (fn) => { timers.push(fn); return timers.length; },
    });
    const received = [];
    host.bridge.receive((raw) => received.push(JSON.parse(raw)));
    const tick = () => { for (const fn of timers) fn(); };
    return { screen, host, c, win, doc, parent, placeholder, observers: made, hls, video, received, feed: (m) => feed(JSON.stringify(m)), tick };
}

/// A report from the room, sampled `agoMs` before now.
const report = (c, position, { playing = true, holding = false, agoMs = 0 } = {}) =>
    ({ type: 'playhead', position, playing, holding, sampledAtEpochMs: c.t - agoMs });

// ── the followed clock ───────────────────────────────────────────────

test('follower_Playing_RunsOnThePagesClockAtTheSongsRate', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ offsetSeconds: 30, rate: 1.25, now: c.now });

    follower.play();
    c.advance(2000);

    assert.equal(follower.songTime(), 32.5);
    // What player.js's songClock makes of it, as it does of an element or a mix.
    assert.equal(30 + follower.currentTime * 1.25, 32.5);
});

test('follower_Paused_HoldsItsPlace', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });
    follower.play();
    c.advance(1500);
    follower.pause();
    c.advance(5000);

    assert.equal(follower.songTime(), 1.5);
    assert.equal(follower.paused, true);
});

test('follower_ARoomReportFarOff_MovesTheClockThere', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });
    follower.play();
    c.advance(1000);

    // The room is at 61 s, sampled 200 ms ago and playing: 61.2 now.
    assert.equal(follower.follow(report(c, 61, { agoMs: 200 })), true);
    assert.ok(Math.abs(follower.songTime() - 61.2) < 1e-9);
});

test('follower_WithinTheThreshold_PlaysFreely', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });
    follower.play();
    c.advance(100);
    follower.follow(report(c, 0.1));
    c.advance(9_900);

    assert.equal(follower.follow(report(c, 10 + 0.24)), false);
    assert.equal(follower.follow(report(c, 10 - 0.24)), false);
    assert.equal(follower.songTime(), 10);

    assert.equal(follower.follow(report(c, 10 + 0.26)), true, 'past a quarter second it is moved');
    assert.ok(Math.abs(follower.songTime() - 10.26) < 1e-9);
});

// The room takes a moment to start where this page starts at once: the first report of it under way
// after the play places the clock, however close, so the words don't run a start-up delay ahead.
test('follower_TheFirstReportAfterAPlay_PlacesTheClockOutright', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });
    follower.play();
    c.advance(100);

    // The room, still starting: not yet playing. It does not settle the place.
    assert.equal(follower.follow(report(c, 0, { playing: false })), false);
    assert.equal(follower.songTime(), 0.1);

    // Under way, 170 ms behind: placed, though inside the threshold.
    c.advance(900);
    assert.equal(follower.follow(report(c, 0.83)), true);
    assert.ok(Math.abs(follower.songTime() - 0.83) < 1e-9);

    // After that it plays freely again.
    c.advance(1000);
    assert.equal(follower.follow(report(c, 1.83 + 0.2)), false);
});

test('follower_ThresholdIsAQuarterSecond', () => {
    assert.equal(page().$('HOST_DISPLAY_RESYNC_SECONDS'), 0.25);
});

test('follower_AReportSampledBeforeTheLastMove_IsOldNews', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });
    c.advance(100);
    follower.currentTime = 90; // the host's seek

    // The host reports at once after a command, from the room's sample before it.
    assert.equal(follower.follow(report(c, 12, { agoMs: 50, playing: false })), false);
    assert.equal(follower.songTime(), 90);
});

test('follower_AHoldAtTheTop_IsLeftToThePagesOwnLeadIn', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });
    c.advance(100);

    assert.equal(follower.follow(report(c, 0, { holding: true, playing: true })), false);
});

test('follower_TheReportAPageJoiningMidSongIsHanded_PlacesIt', () => {
    const screen = page();
    const c = clock();
    const follower = screen.createPlayheadFollower({ now: c.now });

    // Replayed before the play: sampled a moment before the follower existed.
    assert.equal(follower.follow(report(c, 95, { agoMs: 400, playing: true })), true);
    assert.ok(Math.abs(follower.songTime() - 95.4) < 1e-9);
});

test('follower_IsSilent', () => {
    const screen = page();
    const follower = screen.createPlayheadFollower({});
    // No element, no audio context: nothing in it could make a sound.
    assert.equal(typeof follower.analysisSource, 'undefined');
    assert.equal(follower.readyState, 4);
    assert.equal(follower.ended, false);
});

// ── the muted video copy ─────────────────────────────────────────────

test('mirror_Attached_IsMutedAndStartsAtThePlayhead', () => {
    const screen = page();
    const c = clock();
    const { Hls, instances } = createFakeHls({ manifestOnAttach: true });
    const follower = screen.createPlayheadFollower({ now: c.now });
    follower.follow(report(c, 42, { playing: false }));
    const video = fakeVideo();
    video.readyState = 4;
    const mirror = screen.createVideoMirror({ el: video, follower, url: 'http://host/media/s/stream.m3u8', Hls });

    mirror.attach();

    assert.equal(instances.length, 1);
    assert.equal(instances[0].url, 'http://host/media/s/stream.m3u8');
    assert.equal(video.muted, true);
    assert.equal(video.defaultMuted, true);
    assert.equal(video.currentTime, 42);
});

test('mirror_DriftPastTheThreshold_SeeksBackToThePlayhead', () => {
    const screen = page();
    const c = clock();
    const { Hls } = createFakeHls({ manifestOnAttach: true });
    const follower = screen.createPlayheadFollower({ now: c.now });
    const video = fakeVideo();
    video.readyState = 4;
    const mirror = screen.createVideoMirror({ el: video, follower, url: 'u', Hls });
    follower.play();
    mirror.attach();

    c.advance(10_000);
    video.currentTime = 10.2;
    assert.equal(mirror.sync(), false, 'under a quarter second it plays on');
    assert.equal(video.currentTime, 10.2);

    video.currentTime = 9.6;
    assert.equal(mirror.sync(), true);
    assert.equal(video.currentTime, 10);
    assert.equal(video.paused, false, 'it plays while the host has the song playing');
});

test('mirror_FollowsTheHostsPause', () => {
    const screen = page();
    const c = clock();
    const { Hls } = createFakeHls({ manifestOnAttach: true });
    const follower = screen.createPlayheadFollower({ now: c.now });
    const video = fakeVideo();
    const mirror = screen.createVideoMirror({ el: video, follower, url: 'u', Hls });
    follower.play();
    mirror.attach();
    assert.equal(video.paused, false);

    follower.pause();
    mirror.sync();
    assert.equal(video.paused, true);
});

test('mirror_Detached_StopsDecoding', () => {
    const screen = page();
    const { Hls, instances } = createFakeHls({ manifestOnAttach: true });
    const follower = screen.createPlayheadFollower({});
    const video = fakeVideo();
    const mirror = screen.createVideoMirror({ el: video, follower, url: 'u', Hls });
    follower.play();
    mirror.attach();

    mirror.detach();

    assert.equal(instances[0].destroyed, true);
    assert.equal(video.paused, true);
    assert.equal(mirror.attached, false);
});

// ── the host display ─────────────────────────────────────────────────

const load = (extra = {}) => ({ type: 'load', url: 'http://host/media/s/stream.m3u8', songOffsetSeconds: 0, rate: 1, stems: [], ...extra });
const lyricsWithPages = { pages: [{ showFromSeconds: 1, showUntilSeconds: 5, lines: [] }] };

/// A load held by the display, as player.js's onFollowedLoad hands it over, and played.
function loadedAndPlaying(d, message = load()) {
    const follower = d.host.follow(message, message.songOffsetSeconds || 0, message.rate || 1);
    follower.play();
    return follower;
}

test('bridge_NeverSendsAnything', () => {
    const d = display();
    loadedAndPlaying(d);
    d.feed(report(d.c, 12));

    // The page's own send goes to the bridge; here it must go nowhere at all.
    assert.equal(d.host.bridge.send(JSON.stringify({ type: 'ended', position: 12 })), undefined);
    assert.equal(d.host.bridge.send(JSON.stringify({ type: 'ready' })), undefined);
    assert.deepEqual(d.parent.posted, [], 'nothing posted to the console either');
});

test('feed_PageMessages_GoToThePage_AndPlayheadsToTheClock', () => {
    const d = display();
    d.feed({ type: 'timed-lyrics', lyrics: null });
    d.feed({ type: 'play' });
    const follower = loadedAndPlaying(d);
    d.feed(report(d.c, 33));

    assert.deepEqual(plain(d.received).map((m) => m.type), ['timed-lyrics', 'play']);
    assert.equal(follower.songTime(), 33);
});

test('feed_TheLocalDisplaysState_SetsTheIdleText', () => {
    const d = display();
    assert.equal(d.placeholder.textContent, d.screen.$('HOST_DISPLAY_NO_SCREEN_TEXT'));

    d.feed({ type: 'host-display', screenConnected: true });
    assert.equal(d.placeholder.textContent, d.screen.$('HOST_DISPLAY_IDLE_TEXT'));
    assert.deepEqual(d.received, [], 'not a page message');
});

test('video_ASongWithNoWordsOrDrawnPicture_ShowsItsOwnPictureOncePlayed', () => {
    const d = display();
    const follower = d.host.follow(load(), 0, 1);
    d.host.words(null);
    assert.equal(d.hls.instances.length, 0, 'nothing decoded before the host plays it');

    follower.play();

    assert.equal(d.hls.instances.length, 1);
    assert.equal(d.video.muted, true);
});

test('video_ASongWithWords_ShowsTheWordsNotItsPicture', () => {
    const d = display();
    loadedAndPlaying(d);
    assert.equal(d.host.mirror.attached, true);

    d.host.words(lyricsWithPages);
    assert.equal(d.host.mirror.attached, false);
    assert.equal(d.hls.instances[0].destroyed, true);

    d.host.words(null);
    assert.equal(d.host.mirror.attached, true, 'words taken away, the picture is back');
});

test('video_ACdgDrawnFromItsBytes_DecodesNoStream', () => {
    const d = display();
    loadedAndPlaying(d, load({ graphics: { kind: 'cdg', url: 'http://host/media/s/karaoke.cdg' } }));
    assert.equal(d.host.mirror, null);
    assert.equal(d.hls.instances.length, 0);
});

test('video_AStemsSong_DecodesNoStream', () => {
    const d = display();
    loadedAndPlaying(d, load({ stems: [{ role: 'Music', url: 'a.ogg' }] }));
    assert.equal(d.hls.instances.length, 0);
});

test('video_FollowsThePlayhead_OnTheSyncTick', () => {
    const d = display();
    const follower = loadedAndPlaying(d);
    d.video.readyState = 4;
    d.feed(report(d.c, 120));
    assert.equal(follower.songTime(), 120);
    assert.equal(d.video.currentTime, 120, 'a resync of the clock takes the picture with it');

    d.c.advance(1000);
    d.video.currentTime = 120.1;
    d.tick();
    assert.equal(d.video.currentTime, 121);
});

// ── resting out of view ──────────────────────────────────────────────

test('rest_ConsoleHidden_DrawsAndDecodesNothing_ThenComesBackAtThePlayhead', () => {
    const d = display();
    const follower = loadedAndPlaying(d);
    d.video.readyState = 4;
    let drawn = 0;
    const loop = () => { drawn++; d.win.requestAnimationFrame(loop); };
    d.win.requestAnimationFrame(loop);
    d.win.runFrames();
    assert.equal(drawn, 1);

    d.doc.setVisibility('hidden');

    assert.equal(d.host.inView, false);
    assert.equal(d.host.mirror.attached, false, 'the copy is let go');
    assert.equal(d.hls.instances[0].destroyed, true);
    assert.equal(d.win.runFrames(), 0, 'no frame is drawn');
    assert.equal(drawn, 1);

    // The room plays on meanwhile.
    d.c.advance(30_000);
    d.feed(report(d.c, 75));

    d.doc.setVisibility('visible');

    assert.equal(d.host.inView, true);
    assert.equal(d.win.runFrames(), 1, 'the loop that waited draws again');
    assert.equal(drawn, 2);
    assert.equal(d.hls.instances.length, 2, 'a fresh copy, attached again');
    assert.equal(d.video.currentTime, follower.songTime());
    assert.equal(d.video.currentTime, 75);
});

test('rest_SquareOffScreen_RestsLikeAHiddenWindow', () => {
    const d = display();
    loadedAndPlaying(d);
    const [observer] = d.observers;
    assert.equal(observer.targets[0], d.doc.documentElement);

    observer.report(false);
    assert.equal(d.host.inView, false);
    assert.equal(d.host.mirror.attached, false);
    assert.equal(d.host.gate.open, false);

    observer.report(true);
    assert.equal(d.host.inView, true);
    assert.equal(d.host.mirror.attached, true);
    assert.equal(d.host.gate.open, true);
});

test('rest_TheConsoleSaysItCannotSeeTheSquare_Rests', () => {
    const d = display();
    loadedAndPlaying(d);

    d.win.post({ khostHostDisplay: 'view', visible: false });
    assert.equal(d.host.inView, false);

    // Only the console holding the square speaks for it.
    d.win.post({ khostHostDisplay: 'view', visible: true }, { stranger: true });
    assert.equal(d.host.inView, false);

    d.win.post({ khostHostDisplay: 'view', visible: true });
    assert.equal(d.host.inView, true);
});

test('rest_StartingHidden_DecodesNothingUntilSeen', () => {
    const d = display();
    d.doc.setVisibility('hidden');
    loadedAndPlaying(d);
    assert.equal(d.hls.instances.length, 0);

    d.doc.setVisibility('visible');
    assert.equal(d.hls.instances.length, 1);
});

test('rest_APageBuiltWithoutIt_NeverRests', () => {
    const d = display({ restWhenHidden: false });
    loadedAndPlaying(d);
    d.doc.setVisibility('hidden');
    assert.equal(d.host.inView, true);
    assert.equal(d.host.gate, null);
});

// ── the frame gate ───────────────────────────────────────────────────

test('frameGate_Held_ParksFramesAndTakesBackOnesAskedFor', () => {
    const screen = page();
    const { win } = fakeWindow();
    const gate = screen.createFrameGate(win);
    const ran = [];
    win.requestAnimationFrame(() => ran.push('asked before'));

    gate.hold();
    const id = win.requestAnimationFrame(() => ran.push('asked while held'));
    assert.notEqual(id, 0, 'a loop that keeps its id to know one is pending still gets one');
    assert.equal(win.runFrames(), 0);
    assert.equal(gate.parked, 2);

    gate.release();
    win.runFrames();
    assert.deepEqual(ran, ['asked before', 'asked while held']);
});

test('frameGate_ACanceledParkedFrame_NeverRuns', () => {
    const screen = page();
    const { win } = fakeWindow();
    const gate = screen.createFrameGate(win);
    gate.hold();
    let ran = false;
    const id = win.requestAnimationFrame(() => { ran = true; });
    win.cancelAnimationFrame(id);
    gate.release();
    win.runFrames();
    assert.equal(ran, false);
});

// ── a CD+G drawn on the followed clock ───────────────────────────────

/// A 2D context that records what was drawn.
function recordingContext(log) {
    return {
        imageSmoothingEnabled: true,
        clearRect(...args) { log.push(['clearRect', ...args]); },
        createImageData(w, h) { return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) }; },
        putImageData(image) { log.push(['putImageData', Uint8ClampedArray.from(image.data)]); },
        drawImage(...args) { log.push(['drawImage', ...args.slice(1)]); },
    };
}

test('cdg_InTheHostDisplay_DrawsTheRoomsMoment_AndNothingWhileResting', async () => {
    const d = display();
    const bytes = discs.makeAllCases();
    const follower = loadedAndPlaying(d, load({ graphics: { kind: 'cdg', url: 'http://host/media/s/karaoke.cdg' } }));
    const log = [];
    const bufferLog = [];
    const canvas = { hidden: true, width: 0, height: 0, clientWidth: 300, clientHeight: 300, getContext: () => recordingContext(log) };
    const bufferContext = recordingContext(bufferLog);
    // On the page's own frames, which the display holds back while it rests.
    const picture = d.screen.createCdgPicture(canvas, {
        clock: () => follower.songTime(),
        fetchBytes: () => Promise.resolve(bytes.buffer.slice(0)),
        requestFrame: (f) => d.win.requestAnimationFrame(f),
        createBuffer: () => ({ width: 300, height: 216, getContext: () => bufferContext }),
        pixelRatio: () => 1,
    });
    const decoder = d.screen.createCdgDecoder(bytes);
    const lastPut = () => bufferLog.filter((e) => e[0] === 'putImageData').at(-1)[1];

    d.feed(report(d.c, 20, { playing: false }));
    follower.pause();
    await picture.show('http://host/media/s/karaoke.cdg');
    d.win.runFrames();
    assert.deepEqual(lastPut(), Uint8ClampedArray.from(decoder.frameAt(20)));

    d.doc.setVisibility('hidden');
    const puts = bufferLog.length;
    d.feed(report(d.c, 40, { playing: false }));
    assert.equal(d.win.runFrames(), 0);
    assert.equal(bufferLog.length, puts, 'nothing drawn while resting');

    d.doc.setVisibility('visible');
    d.win.runFrames();
    assert.deepEqual(lastPut(), Uint8ClampedArray.from(decoder.frameAt(40)), 'back at the room\'s moment');
});
