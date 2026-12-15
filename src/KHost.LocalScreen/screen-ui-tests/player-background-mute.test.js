'use strict';

// player.js muteBackground: break music kept running silently under a singer. The second channel
// fades to nothing but keeps playing (no pause, same source), and comes back up to the host's level
// from wherever the track has got to. Lifted out of player.js, which wires the whole page at its top
// level, and run against a fake element and a clock the test moves.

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

/// A page whose background element records what it is asked, at a host level of 0.8, playing a bed.
function page() {
    let now = 0;
    const timers = new Map();
    let nextTimer = 1;
    const background = {
        volume: 0.8, src: 'bed.m3u8', plays: 0, pauses: 0, loads: 0,
        play() { this.plays++; return Promise.resolve(); },
        pause() { this.pauses++; },
        removeAttribute(name) { if (name === 'src') this.src = ''; },
        load() { this.loads++; },
    };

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
        ${lifted('teardownBackground')}
        ${lifted('fadeOutBackground')}
        ${lifted('muteBackground')}
        ${lifted('onBgPlay')}
        ${lifted('onBgStop')}
        ${lifted('onBgVolume')}
        ${lifted('onBgMute')}
    `, context);

    const advance = (ms) => {
        now += ms;
        for (const fn of [...timers.values()]) fn();
    };

    return { context, background, advance };
}

test('muteBackground_FadesToSilenceAndKeepsPlaying', async () => {
    const { context, background, advance } = page();

    context.muteBackground(true, 2000);
    advance(1000);
    assert.ok(Math.abs(background.volume - 0.4) < 1e-9, `halfway is half the level, was ${background.volume}`);

    advance(1000);
    // Let anything chained on the finished fade run before looking.
    await new Promise((resolve) => setImmediate(resolve));
    assert.equal(background.volume, 0);
    assert.equal(background.pauses, 0);
    assert.equal(background.src, 'bed.m3u8');
});

test('muteBackground_Unmuted_RisesBackToTheHostsLevel', () => {
    const { context, background, advance } = page();
    context.muteBackground(true, 0);

    context.muteBackground(false, 2000);
    advance(1000);
    assert.ok(Math.abs(background.volume - 0.4) < 1e-9, `halfway back is half the level, was ${background.volume}`);

    advance(1000);
    assert.equal(background.volume, 0.8);
    assert.equal(background.plays, 0, 'it never stopped, so it is never started again');
});

// A bed track that runs out under the singer is followed by the next, which must not be heard.
test('loadBackground_WhileMuted_StartsTheNextTrackSilent', () => {
    const { context, background, advance } = page();
    context.muteBackground(true, 0);

    context.loadBackground('next.m3u8', true, 0);
    assert.equal(background.volume, 0);
    assert.equal(background.plays, 1);

    context.loadBackground('after.m3u8', true, 1500);
    advance(1500);
    assert.equal(background.volume, 0, 'a start that would rise stays silent while muted');
});

test('onBgPlay_WhileMuted_StaysSilent', () => {
    const { context, background } = page();
    context.muteBackground(true, 0);

    context.onBgPlay();

    assert.equal(background.volume, 0);
});

// The host's level can move while the bed is silent; unmuting goes to the new level, not the old.
test('onBgVolume_WhileMuted_StaysSilentAndUnmutesToTheNewLevel', () => {
    const { context, background } = page();
    context.muteBackground(true, 0);

    context.onBgVolume({ value: 0.5 });
    assert.equal(background.volume, 0);

    context.muteBackground(false, 0);
    assert.equal(background.volume, 0.5);
});

// A mute that is still fading down when the host unmutes lets go of the channel.
test('muteBackground_UnmutedDuringTheFadeDown_EndsAtTheHostsLevel', () => {
    const { context, background, advance } = page();
    context.muteBackground(true, 2000);
    advance(500);

    context.muteBackground(false, 1000);
    advance(3000);

    assert.equal(background.volume, 0.8);
});

// The other way round: a rise back up that is still running when the host mutes again must not
// carry on up to full after the mute has finished.
test('muteBackground_MutedDuringTheRiseBack_StaysSilent', () => {
    const { context, background, advance } = page();
    context.muteBackground(true, 0);
    context.muteBackground(false, 2000);
    advance(500);

    context.muteBackground(true, 1000);
    advance(1000);
    advance(500);

    assert.equal(background.volume, 0);
});

// Stopping ends the silence too: the next bed is heard again.
test('onBgStop_WhileMuted_LeavesTheNextBedHeard', () => {
    const { context, background } = page();
    context.muteBackground(true, 0);

    context.onBgStop({ fadeMs: 0 });
    context.loadBackground('next.m3u8', true, 0);

    assert.equal(background.volume, 0.8);
});

test('onBgMute_HandsOnWhatTheHostSent', () => {
    const calls = [];
    const context = vm.createContext({ muteBackground: (...args) => calls.push(args) });
    vm.runInContext(lifted('onBgMute'), context);

    context.onBgMute({ muted: true, fadeMs: 1500 });
    context.onBgMute({ muted: false });
    context.onBgMute({ muted: 'yes', fadeMs: -5 });

    assert.deepEqual(JSON.parse(JSON.stringify(calls)), [[true, 1500], [false, 0], [false, 0]]);
});
