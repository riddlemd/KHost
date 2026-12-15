'use strict';

// player.js loadBackground: break music starting on the screen's second channel rises over the fade
// the host asked for, rather than arriving at full. Lifted out of player.js, which wires the whole
// page at its top level, and run against a fake element and a clock the test moves.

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

/// A page whose background element records what it is asked, at a host level of 0.8.
function page() {
    let now = 0;
    const timers = new Map();
    let nextTimer = 1;
    const background = { volume: 1, src: '', plays: 0, play() { this.plays++; return Promise.resolve(); }, pause() {} };

    // The bed's stream is up as soon as it is attached: these tests are about its level.
    const { Hls } = createFakeHls({ manifestOnAttach: true });

    const context = vm.createContext({
        background,
        Hls,
        window: { Hls },
        performance: { now: () => now },
        setInterval: (fn) => { const id = nextTimer++; timers.set(id, fn); return id; },
        clearInterval: (id) => timers.delete(id),
        reportError: () => {},
    });
    vm.runInContext(`
        ${constant('VOLUME_RAMP_TICK_MS')}
        var backgroundVolume = 0.8;
        var backgroundGeneration = 0;
        var backgroundMuted = false;
        var backgroundHls = null;
        ${lifted('rampVolume')}
        ${lifted('destroyHls')}
        ${lifted('isHlsPlaylist')}
        ${lifted('detachBackgroundHls')}
        ${lifted('loadBackground')}
    `, context);

    const advance = (ms) => {
        now += ms;
        for (const fn of [...timers.values()]) fn();
    };

    return { context, background, advance };
}

test('loadBackground_WithNoFade_StartsAtTheHostsLevel', () => {
    const { context, background } = page();

    context.loadBackground('bed.m3u8', true, 0);

    assert.equal(background.volume, 0.8);
    assert.equal(background.plays, 1);
});

test('loadBackground_WithAFade_RisesFromSilenceToTheHostsLevel', () => {
    const { context, background, advance } = page();

    context.loadBackground('bed.m3u8', true, 2000);
    assert.equal(background.volume, 0);
    assert.equal(background.plays, 1);

    advance(1000);
    assert.ok(Math.abs(background.volume - 0.4) < 1e-9, `halfway is half the level, was ${background.volume}`);

    advance(1000);
    assert.equal(background.volume, 0.8);
});

// A stop or another track during the rise takes the channel over: the rise lets go of it.
test('loadBackground_SupersededDuringTheRise_StopsRising', () => {
    const { context, background, advance } = page();
    context.loadBackground('bed.m3u8', true, 2000);
    advance(500);

    vm.runInContext('backgroundGeneration++', context);
    background.volume = 0.123;
    advance(1500);

    assert.equal(background.volume, 0.123);
});

// Loaded paused (no autoplay), there is nothing to rise: it plays at the level when resumed.
test('loadBackground_NotPlaying_IgnoresTheFade', () => {
    const { context, background } = page();

    context.loadBackground('bed.m3u8', false, 2000);

    assert.equal(background.volume, 0.8);
    assert.equal(background.plays, 0);
});

// The host's bg-load message carries the rise as fadeInMs; the handler hands it on, and a message
// with none (or a bad one) starts the bed at its level.
test('onBgLoad_HandsOnTheFadeTheHostSent', () => {
    const calls = [];
    const context = vm.createContext({ loadBackground: (...args) => calls.push(args) });
    vm.runInContext(lifted('onBgLoad'), context);

    context.onBgLoad({ url: 'bed.m3u8', autoplay: true, fadeInMs: 1500 });
    context.onBgLoad({ url: 'bed.m3u8', autoplay: true });
    context.onBgLoad({ url: 'bed.m3u8', autoplay: true, fadeInMs: -5 });

    assert.deepEqual(calls.map((c) => c[2]), [1500, 0, 0]);
});
