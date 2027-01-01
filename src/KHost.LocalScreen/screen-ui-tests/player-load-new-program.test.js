'use strict';

// player.js load over a playing element. The handover (bring the new stream up behind the one the room
// hears, autoplay it, swap on 'playing') is for the same song reopened: a key, tempo or mix change, or a
// play during a stop's fade, which the host sends with reload. A new program (a song after a video ad)
// must come in stopped and wait for the host's play: autoplaying it played the song under the lead-in's
// countdown, and started a plugin's load-without-play by itself. Lifted out of player.js, which wires
// the whole page at its top level, and run against fake elements and a fake hls.js.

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

function constant(name) {
    const match = player.match(new RegExp(`^const ${name} = .*;$`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

/// A one-line function, which lifted() would run on past.
function oneLiner(name) {
    const match = player.match(new RegExp(`^function ${name}\\(.*\\}$`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

function fakeVideo(name) {
    const listeners = new Map();
    return {
        name, volume: 1, paused: true, readyState: 0, currentTime: 0, plays: 0, style: {}, classList: { toggle() {} },
        play() { this.plays++; this.paused = false; return Promise.resolve(); },
        pause() { this.paused = true; },
        removeAttribute() {}, load() {},
        addEventListener(type, fn) { if (!listeners.has(type)) listeners.set(type, []); listeners.get(type).push(fn); },
        dispatch(type) { for (const fn of [...(listeners.get(type) || [])]) fn({}); },
    };
}

const AD = 'http://host/media/ad/stream.m3u8';
const SONG = 'http://host/media/song/stream.m3u8';

/// A page with two video elements, a lead-in that is armed (lead-in grace on, a song with words), and
/// the transport handlers onLoad/onPlay lifted as they are.
function page() {
    const fake = createFakeHls({ manifestOnAttach: true });
    // As hls.js does on destroy: the element it drove is emptied (src removed, load()), so it stops at 0.
    const destroy = fake.Hls.prototype.destroy;
    fake.Hls.prototype.destroy = function () {
        if (this.media) Object.assign(this.media, { paused: true, currentTime: 0, readyState: 0 });
        destroy.call(this);
    };
    const a = fakeVideo('a');
    const b = fakeVideo('b');
    const leadIn = {
        active: false, armed: true, paused: false, started: 0,
        start() { this.active = true; this.started++; },
        cancel() { this.armed = false; this.active = false; },
        resume() {}, pause() {},
    };
    const context = vm.createContext({
        Hls: fake.Hls, window: { Hls: fake.Hls },
        performance: { now: () => 0 },
        setTimeout: () => 1, clearTimeout() {}, setInterval: () => 1, clearInterval() {},
        reportError: () => {}, a, b, leadIn,
        visualizer: { active: false, freeze() {} },
        screenChrome: { drawn: 0, songDrawing() { this.drawn++; } },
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
        function retapVisualizer() {}
        function showWords() {}
        function showLyrics() {}
        function reportState() {}
        function detachStems() {}
        function showSongGraphics() {}
        ${oneLiner('target')} ${lifted('atSongStart')} ${lifted('startPlayback')}
        ${lifted('cancelHandover')} ${lifted('dropOutgoing')} ${lifted('detachHls')} ${lifted('hlsErrorHandler')}
        ${lifted('load')} ${lifted('setPixelated')} ${lifted('attach')} ${lifted('handOver')}
        ${lifted('rampVolume')} ${lifted('retire')} ${lifted('destroyHls')} ${lifted('reveal')}
        ${lifted('onLoad')} ${lifted('onPlay')}
    `, context);
    return { context, a, b, leadIn, instances: fake.instances };
}

/// The host's video ad: load, then play, and the element running. The ad has no words, so nothing is
/// armed for it; the next song's words (lead-in grace on) arm the hold again.
function videoAdPlaying(context, a, leadIn) {
    leadIn.armed = false;
    context.onLoad({ type: 'load', url: AD });
    context.onPlay();
    a.readyState = 4;
    a.currentTime = 5;
    leadIn.armed = true;
}

test('onLoad_ANewSongOverAPlayingVideoAd_ComesInStoppedAndWaitsForPlay', () => {
    const { context, a, b, leadIn, instances } = page();
    videoAdPlaying(context, a, leadIn);

    // The host loads the next singer's song: a new program, no reload.
    context.onLoad({ type: 'load', url: SONG });

    assert.equal(b.plays, 0, 'no second element autoplays a handover');
    assert.equal(context.incoming, null, 'no handover is pending');
    assert.equal(instances[0].destroyed, true, 'the ad\'s stream is let go');
    assert.equal(instances[1].media, a, 'the song is on the element, waiting');
    assert.equal(a.plays, 1, 'only the ad\'s own play so far');
});

test('onLoad_ANewSongOverAPlayingVideoAd_PlaysOnTheHostsPlay', () => {
    const { context, a, b, leadIn } = page();
    videoAdPlaying(context, a, leadIn);
    leadIn.armed = false; // lead-in grace off
    context.onLoad({ type: 'load', url: SONG });

    context.onPlay();

    assert.equal(a.plays, 2, 'the host\'s play starts the song');
    assert.equal(b.plays, 0);
});

test('onLoad_ANewSongOverAPlayingVideoAd_WithLeadInGrace_IsSilentUnderTheCountdown', () => {
    const { context, a, b, leadIn } = page();
    videoAdPlaying(context, a, leadIn);

    context.onLoad({ type: 'load', url: SONG });
    context.onPlay();

    assert.equal(leadIn.started, 1, 'the hold starts');
    assert.equal(a.plays + b.plays, 1, 'nothing but the ad\'s own earlier play: the song waits out the hold');
});

// Control: a key change mid-song reopens the same song, and still hands over without a gap.
test('onLoad_AKeyChangeReloadMidSong_StillHandsOverSeamlessly', () => {
    const { context, a, b, leadIn } = page();
    leadIn.armed = false;
    context.onLoad({ type: 'load', url: SONG });
    context.onPlay();
    a.readyState = 4;
    a.currentTime = 42;

    context.onLoad({ type: 'load', url: 'http://host/media/song/stream-plus-one.m3u8', songOffsetSeconds: 42, reload: true });

    assert.equal(b.plays, 1, 'the rebuilt stream autoplays behind the one playing');
    assert.equal(a.paused, false, 'and the room keeps hearing the old one meanwhile');
    b.dispatch('playing');
    assert.equal(context.current.el, b, 'then swaps in');
});

// Control: a song loaded over a stopped player waits for the host's play.
test('onLoad_ANewSongOverAStoppedPlayer_WaitsForPlay', () => {
    const { context, a, b } = page();
    context.onLoad({ type: 'load', url: AD });
    context.onLoad({ type: 'load', url: SONG });
    assert.equal(a.plays + b.plays, 0);
});

// A play with nothing loaded on the main channel (a plugin's pause and play during a still ad, which
// has no stream): nothing is there to draw, so the still stays up rather than leaving the room black.
test('onPlay_NothingLoaded_LeavesThePictureUp', () => {
    const { context } = page();

    context.onPlay();

    assert.equal(context.screenChrome.drawn, 0);
});

// Control: a song loaded and played takes the screen.
test('onPlay_AfterALoad_TakesTheScreen', () => {
    const { context, leadIn } = page();
    leadIn.armed = false;

    context.onLoad({ type: 'load', url: SONG });
    context.onPlay();

    assert.equal(context.screenChrome.drawn, 1);
});

// Control: a stem song has no stream of its own, and takes the screen as one.
test('onPlay_AStemSong_TakesTheScreen', () => {
    const { context, leadIn } = page();
    leadIn.armed = false;
    vm.runInContext('stemMixer = { volume: 1, currentTime: 0, play() { return Promise.resolve(); } };', context);

    context.onPlay();

    assert.equal(context.screenChrome.drawn, 1);
});
