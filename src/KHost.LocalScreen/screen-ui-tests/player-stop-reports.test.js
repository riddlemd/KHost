'use strict';

// What the page reports once the host has stopped the program. A stop fades the element out (over at
// least a millisecond, and a timer tick at that), and until the fade ends the element is still running:
// its periodic report said it was playing at its own position, and its end said 'ended'. When a still
// or a sound-only ad replaces a video ad, the host stops the video and puts the new ad up at once, so a
// report sent after the stop reached the host as the new ad's and moved or ended it (#5 in the Dec 16
// ads audit). Lifted out of player.js, which wires the whole page at its top level, and run against
// fake elements, a fake hls.js and a clock the test moves.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createFakeHls } = require('./fake-hls.js');

const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');

function lifted(name) {
    const match = player.match(new RegExp(`^(async )?function ${name}\\([\\s\\S]*?^\\}`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

/// A one-line function, which lifted() would run on past.
function oneLiner(name) {
    const match = player.match(new RegExp(`^function ${name}\\(.*\\}$`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

function constant(name) {
    const match = player.match(new RegExp(`^const ${name} = .*;$`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

/// The video elements' listeners, as player.js wires them at its top level.
function videoListeners() {
    const match = player.match(/^videos\.forEach\(\(v\) => \{[\s\S]*?^\}\);$/m);
    if (!match) throw new Error('the video listeners not found in player.js');
    return match[0];
}

function fakeVideo(name) {
    const listeners = new Map();
    return {
        name, volume: 1, paused: true, ended: false, readyState: 0, currentTime: 0, playbackRate: 1, plays: 0,
        style: {}, classList: { toggle() {} },
        play() { this.plays++; this.paused = false; return Promise.resolve(); },
        pause() { this.paused = true; },
        removeAttribute() {}, load() {},
        addEventListener(type, fn) { if (!listeners.has(type)) listeners.set(type, []); listeners.get(type).push(fn); },
        dispatch(type) { for (const fn of [...(listeners.get(type) || [])]) fn({}); },
    };
}

function page() {
    let now = 0;
    const timers = new Map();
    let nextTimer = 1;
    const fake = createFakeHls({ manifestOnAttach: true });
    // As hls.js does on destroy: the element it drove is emptied, so it stops at 0.
    const destroy = fake.Hls.prototype.destroy;
    fake.Hls.prototype.destroy = function () {
        if (this.media) Object.assign(this.media, { paused: true, currentTime: 0, readyState: 0 });
        destroy.call(this);
    };
    const a = fakeVideo('a');
    const b = fakeVideo('b');
    const sent = [];
    const noop = () => {};
    const layer = () => ({ style: {} });
    const context = vm.createContext({
        Hls: fake.Hls, window: { Hls: fake.Hls },
        performance: { now: () => now },
        Date: { now: () => 1000 + now },
        setTimeout: () => 0, clearTimeout: noop,
        setInterval: (fn) => { const id = nextTimer++; timers.set(id, fn); return id; },
        clearInterval: (id) => timers.delete(id),
        reportError: noop, send: (payload) => sent.push(payload), a, b,
        leadIn: { active: false, armed: false, paused: false, start: noop, cancel: noop, resume: noop, pause: noop },
        visualizer: { active: false, freeze: noop, hide: noop, setAudio: noop },
        screenChrome: { stops: 0, songDrawing: noop, songEnded: noop, songStopping() { this.stops++; } },
        overlay: { clear: noop },
        songLayers: [layer(), layer()],
    });
    vm.runInContext(`
        ${constant('HANDOVER_TIMEOUT_MS')}
        ${constant('CROSSFADE_MS')}
        ${constant('VOLUME_RAMP_TICK_MS')}
        ${constant('MAX_MEDIA_RECOVERIES')}
        ${constant('MAX_NETWORK_RESTARTS')}
        ${constant('SONG_START_TOLERANCE_SECONDS')}
        ${constant('PLAY_RETRY_MS')}
        var videos = [a, b];
        var current = { el: a, hls: null };
        var incoming = null;
        var outgoing = null;
        var stemMixer = null;
        var currentVolume = 1;
        var transportMoves = 0;
        var playbackGeneration = 0;
        var songOffsetSeconds = 0;
        var songRate = 1;
        var words = { led: false };
        function retapVisualizer() {}
        function showWords() {}
        function showLyrics() {}
        function detachStems() {}
        function releaseElementTap() {}
        function showSongGraphics() {}
        var cdgPicture = { clear() {} };
        var hostStopped = false;
        var stemEndReported = null;
        ${oneLiner('target')} ${lifted('atSongStart')} ${lifted('startPlayback')}
        ${lifted('cancelHandover')} ${lifted('dropOutgoing')} ${lifted('detachHls')} ${lifted('hlsErrorHandler')}
        ${lifted('load')} ${lifted('setPixelated')} ${lifted('attach')} ${lifted('handOver')}
        ${lifted('rampVolume')} ${lifted('retire')} ${lifted('destroyHls')} ${lifted('reveal')} ${lifted('teardown')}
        ${lifted('waitUnlessSuperseded')} ${lifted('fadeOutAndStop')} ${lifted('reportState')} ${lifted('reportStemEnd')}
        ${lifted('onLoad')} ${lifted('onPlay')} ${lifted('onStop')}
        ${videoListeners()}
    `, context);

    const advance = (ms) => {
        now += ms;
        for (const fn of [...timers.values()]) fn();
    };
    const settle = () => new Promise((resolve) => setImmediate(resolve));
    const plain = () => JSON.parse(JSON.stringify(sent));
    return { context, a, b, sent, plain, advance, settle, leadIn: context.leadIn };
}

/// A video ad loaded and played by the host, 15 s in.
function videoAdPlaying({ context, a }) {
    context.onLoad({ type: 'load', url: 'http://host/media/ad/stream.m3u8' });
    context.onPlay();
    a.readyState = 4;
    a.currentTime = 15;
}

// Control: a playing video reports itself playing, and its end.
test('reportState_VideoPlaying_ReportsItPlayingAndItsEnd', () => {
    const fixture = page();
    videoAdPlaying(fixture);

    fixture.context.reportState();
    fixture.a.dispatch('ended');

    const [state, ended] = fixture.plain();
    assert.equal(state.type, 'state');
    assert.equal(state.playing, true);
    assert.equal(state.position, 15);
    assert.equal(ended.type, 'ended');
});

test('reportState_AfterTheHostsStop_DuringTheFade_DoesNotReportTheOldVideoPlaying', () => {
    const fixture = page();
    videoAdPlaying(fixture);

    // The host replaces the video ad with a still: stop with no fade, then the still.
    fixture.context.onStop({ fadeMs: 0 });
    assert.equal(fixture.a.paused, false, 'the element is still running until the fade\'s tick');
    fixture.context.reportState();

    const states = fixture.plain().filter((m) => m.type === 'state');
    assert.equal(states.length, 1);
    assert.equal(states[0].playing, false);
    assert.equal(states[0].holding, false);
});

test('videoEnded_AfterTheHostsStop_DuringTheFade_IsNotReported', () => {
    const fixture = page();
    videoAdPlaying(fixture);

    fixture.context.onStop({ fadeMs: 0 });
    fixture.a.dispatch('ended');

    assert.deepEqual(fixture.plain().filter((m) => m.type === 'ended'), []);
});

test('afterTheHostsStop_OnceFaded_ReportsTheStopAndNothingPlaying', async () => {
    const fixture = page();
    videoAdPlaying(fixture);

    fixture.context.onStop({ fadeMs: 0 });
    fixture.advance(16);
    await fixture.settle();
    fixture.context.reportState();

    const states = fixture.plain().filter((m) => m.type === 'state');
    assert.deepEqual(states.map((s) => [s.position, s.playing]), [[0, false], [0, false]]);
});

// A CD+G drawn by the page (a venue showing its background behind the disc) dims with the stop, as the
// words do, and goes once the fade is out; a play during the fade keeps it.
test('afterTheHostsStop_OnceFaded_TakesTheCdgPictureDown', async () => {
    const fixture = page();
    fixture.context.cdgPicture = { clears: 0, clear() { this.clears++; } };
    videoAdPlaying(fixture);

    fixture.context.onStop({ fadeMs: 0 });
    assert.equal(fixture.context.cdgPicture.clears, 0, 'still up while the fade runs');
    fixture.advance(16);
    await fixture.settle();

    assert.equal(fixture.context.cdgPicture.clears, 1);
});

test('aPlayDuringTheStopsFade_LeavesTheCdgPictureUp', async () => {
    const fixture = page();
    fixture.context.cdgPicture = { clears: 0, clear() { this.clears++; } };
    videoAdPlaying(fixture);

    fixture.context.onStop({ fadeMs: 200 });
    fixture.advance(50);
    fixture.context.onPlay();
    fixture.advance(300);
    await fixture.settle();

    assert.equal(fixture.context.cdgPicture.clears, 0);
});

// A play during a stop's fade takes the song back: it is the program again, and reported as one.
test('reportState_APlayDuringTheStopsFade_ReportsPlayingAgain', () => {
    const fixture = page();
    videoAdPlaying(fixture);

    fixture.context.onStop({ fadeMs: 2000 });
    fixture.context.onPlay();
    fixture.context.reportState();
    fixture.a.dispatch('ended');

    const messages = fixture.plain();
    assert.equal(messages.find((m) => m.type === 'state').playing, true);
    assert.equal(messages.filter((m) => m.type === 'ended').length, 1);
});

// The next load is a new program, reported from its play on.
test('reportState_ALoadAfterTheStop_ReportsTheNewProgramOnceItPlays', () => {
    const fixture = page();
    videoAdPlaying(fixture);
    fixture.context.onStop({ fadeMs: 0 });

    fixture.context.onLoad({ type: 'load', url: 'http://host/media/next/stream.m3u8' });
    fixture.context.onPlay();
    fixture.a.readyState = 4;
    fixture.a.currentTime = 1;
    fixture.context.reportState();

    assert.equal(fixture.plain().find((m) => m.type === 'state').playing, true);
});

// A song stopped during its lead-in hold: the hold is paused under the fade, and nothing is held any more.
test('reportState_AfterTheHostsStop_DuringALeadInHold_ReportsNothingHeld', () => {
    const fixture = page();
    videoAdPlaying(fixture);
    fixture.leadIn.active = true;

    fixture.context.onStop({ fadeMs: 2000 });
    fixture.context.reportState();

    const state = fixture.plain().find((m) => m.type === 'state');
    assert.deepEqual([state.holding, state.playing], [false, false]);
});

// A stem mix has no element to fire 'ended'; the page tells its end itself, but not for a mix fading
// out under the host's stop.
test('reportStemEnd_AfterTheHostsStop_DuringTheFade_IsNotReported', () => {
    const fixture = page();
    vm.runInContext('stemMixer = { ended: true, currentTime: 30, play() { return Promise.resolve(); }, fadeOut() {} };', fixture.context);

    fixture.context.onStop({ fadeMs: 2000 });
    fixture.context.reportStemEnd();
    assert.deepEqual(fixture.plain().filter((m) => m.type === 'ended'), []);

    // Control: played on (a play during the fade), its end is told.
    fixture.context.onPlay();
    fixture.context.reportStemEnd();
    assert.equal(fixture.plain().filter((m) => m.type === 'ended').length, 1);
});

// The picture side hears of the stop as it arrives, so a still sent during the fade is left up at its end.
test('onStop_TellsThePictureTheStopHasArrived', () => {
    const fixture = page();
    videoAdPlaying(fixture);

    fixture.context.onStop({ fadeMs: 0 });

    assert.equal(fixture.context.screenChrome.stops, 1);
});
