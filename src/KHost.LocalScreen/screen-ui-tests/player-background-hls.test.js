'use strict';

// player.js loadBackground on an HLS stream: the screen's engine has no native HLS, so break music
// and an ad's bed (both HLS streams the host encodes) set as the element's src failed at once with
// "no supported source" and the room heard nothing. The second channel plays them through its own
// hls.js instance, as a song does. Lifted out of player.js, which wires the whole page at its top
// level, and run against a fake element, a fake hls.js and a clock the test moves.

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

/// The element's listeners, as player.js wires them at its top level.
function backgroundListeners() {
    const ended = player.match(/^background\.addEventListener\('ended'.*$/m);
    if (!ended) throw new Error('the background ended listener not found in player.js');
    return ended[0];
}

const STREAM = 'http://localhost:5261/media/abc/stream.m3u8';

/// A page whose background element records what it is asked, at a host level of 0.8.
function page({ hls = true } = {}) {
    let now = 0;
    const timers = new Map();
    let nextTimer = 1;
    const listeners = new Map();
    const background = {
        volume: 1, src: '', plays: 0, pauses: 0, loads: 0,
        play() { this.plays++; return Promise.resolve(); },
        pause() { this.pauses++; },
        removeAttribute(name) { if (name === 'src') this.src = ''; },
        load() { this.loads++; },
        addEventListener(type, fn) { if (!listeners.has(type)) listeners.set(type, []); listeners.get(type).push(fn); },
        dispatch(type) { for (const fn of listeners.get(type) || []) fn({}); },
    };
    const fake = createFakeHls();
    const errors = [];
    const sent = [];

    const context = vm.createContext({
        background,
        Hls: hls ? fake.Hls : undefined,
        window: hls ? { Hls: fake.Hls } : {},
        performance: { now: () => now },
        setInterval: (fn) => { const id = nextTimer++; timers.set(id, fn); return id; },
        clearInterval: (id) => timers.delete(id),
        reportError: (message) => errors.push(String(message)),
        send: (payload) => sent.push(payload),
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
        ${lifted('onBgLoad')}
        ${lifted('onBgPlay')}
        ${lifted('onBgPause')}
        ${lifted('onBgStop')}
        ${lifted('onBgVolume')}
        ${lifted('onBgMute')}
        ${backgroundListeners()}
    `, context);

    const advance = (ms) => {
        now += ms;
        for (const fn of [...timers.values()]) fn();
    };

    return { context, background, instances: fake.instances, Hls: fake.Hls, errors, sent, advance };
}

// The smoke run's message: {type:'bg-load', url:'.../stream.m3u8', autoplay:true, fadeInMs:1500}.
test('onBgLoad_HlsStream_PlaysThroughItsOwnHlsJsOnTheBackground', () => {
    const { context, background, instances, Hls } = page();

    context.onBgLoad({ url: STREAM, autoplay: true, fadeInMs: 0 });

    assert.equal(instances.length, 1);
    assert.equal(instances[0].url, STREAM);
    assert.equal(instances[0].media, background);
    assert.equal(background.src, '', 'the element is never pointed at the playlist itself');

    // As a song's: nothing to play until the manifest is in.
    assert.equal(background.plays, 0);
    instances[0].emit(Hls.Events.MANIFEST_PARSED);
    assert.equal(background.plays, 1);
    assert.equal(background.volume, 0.8);
});

test('loadBackground_HlsWithAFade_RisesFromSilenceOnceTheManifestIsIn', () => {
    const { context, background, instances, Hls, advance } = page();

    context.loadBackground(STREAM, true, 2000);
    assert.equal(background.volume, 0);
    advance(500);
    assert.equal(background.volume, 0, 'nothing rises before the stream can play');

    instances[0].emit(Hls.Events.MANIFEST_PARSED);
    assert.equal(background.plays, 1);
    advance(1000);
    assert.ok(Math.abs(background.volume - 0.4) < 1e-9, `halfway is half the level, was ${background.volume}`);

    advance(1000);
    assert.equal(background.volume, 0.8);
});

// Kept running under a singer: the next track starts unheard, as it does on a plain file.
test('loadBackground_HlsWhileMuted_StartsSilent', () => {
    const { context, background, instances, Hls, advance } = page();
    context.muteBackground(true, 0);

    context.loadBackground(STREAM, true, 1500);
    instances[0].emit(Hls.Events.MANIFEST_PARSED);
    advance(1500);

    assert.equal(background.plays, 1);
    assert.equal(background.volume, 0);
});

test('loadBackground_HlsNotPlaying_AttachesWithoutStarting', () => {
    const { context, background, instances, Hls } = page();

    context.loadBackground(STREAM, false, 2000);
    instances[0].emit(Hls.Events.MANIFEST_PARSED);

    assert.equal(instances[0].media, background);
    assert.equal(background.plays, 0);
    assert.equal(background.volume, 0.8);
});

// A query or a fragment after the playlist's name is still a playlist.
test('loadBackground_HlsUrlWithAQuery_StillGoesThroughHlsJs', () => {
    const { context, background, instances } = page();

    context.loadBackground(`${STREAM}?token=1`, true, 0);

    assert.equal(instances.length, 1);
    assert.equal(background.src, '');
});

// The next library track: the old stream goes, so two streams never feed one element.
test('loadBackground_Again_DestroysThePreviousInstance', () => {
    const { context, background, instances } = page();
    context.loadBackground(STREAM, true, 0);

    context.loadBackground('http://localhost:5261/media/def/stream.m3u8', true, 0);

    assert.equal(instances.length, 2);
    assert.equal(instances[0].destroyed, true);
    assert.equal(instances[1].destroyed, false);
    assert.equal(instances[1].media, background);
});

test('onBgStop_WithNoFade_DestroysTheInstance', () => {
    const { context, instances } = page();
    context.loadBackground(STREAM, true, 0);

    context.onBgStop({ fadeMs: 0 });

    assert.equal(instances[0].destroyed, true);
});

test('onBgStop_WithAFade_DestroysTheInstanceOnceFaded', async () => {
    const { context, instances, Hls, advance } = page();
    context.loadBackground(STREAM, true, 0);
    instances[0].emit(Hls.Events.MANIFEST_PARSED);

    context.onBgStop({ fadeMs: 1000 });
    assert.equal(instances[0].destroyed, false, 'still heard while it fades');

    advance(1000);
    await new Promise((resolve) => setImmediate(resolve));
    assert.equal(instances[0].destroyed, true);
});

// A plugin may hand the second channel a plain file, which the element opens itself.
test('loadBackground_PlainFile_KeepsUsingTheElementsSrc', () => {
    const { context, background, instances } = page();

    context.loadBackground('http://localhost:5261/bed.mp3', true, 0);

    assert.equal(instances.length, 0);
    assert.equal(background.src, 'http://localhost:5261/bed.mp3');
    assert.equal(background.plays, 1);
});

test('loadBackground_PlainFileAfterAStream_DestroysTheStream', () => {
    const { context, background, instances } = page();
    context.loadBackground(STREAM, true, 0);

    context.loadBackground('http://localhost:5261/bed.mp3', true, 0);

    assert.equal(instances[0].destroyed, true);
    assert.equal(background.src, 'http://localhost:5261/bed.mp3');
});

test('loadBackground_HlsFatalError_IsReportedAndTheInstanceGoes', () => {
    const { context, instances, Hls, errors } = page();
    context.loadBackground(STREAM, true, 0);

    instances[0].emit(Hls.Events.ERROR, { fatal: false, type: Hls.ErrorTypes.NETWORK_ERROR, details: 'fragLoadTimeOut' });
    assert.deepEqual(errors, [], 'hls.js retries a non-fatal error itself');
    assert.equal(instances[0].destroyed, false);

    instances[0].emit(Hls.Events.ERROR, { fatal: true, type: Hls.ErrorTypes.NETWORK_ERROR, details: 'manifestLoadError' });
    assert.deepEqual(errors, ['background hls: manifestLoadError']);
    assert.equal(instances[0].destroyed, true);
});

test('loadBackground_NoMediaSourceExtensions_SaysSoRatherThanFailingSilently', () => {
    const { context, background, errors } = page({ hls: false });

    context.loadBackground(STREAM, true, 0);

    assert.equal(errors.length, 1);
    assert.match(errors[0], /hls\.js/);
    assert.equal(background.src, '');
});

// The host moves the library on to the next track on bg-ended, which the element itself fires when an
// hls.js stream runs out, as a song's does.
test('backgroundEnded_WithAStreamAttached_TellsTheHost', () => {
    const { context, background, instances, Hls, sent } = page();
    context.loadBackground(STREAM, true, 0);
    instances[0].emit(Hls.Events.MANIFEST_PARSED);

    background.dispatch('ended');

    assert.deepEqual(JSON.parse(JSON.stringify(sent)), [{ type: 'bg-ended' }]);
});

// The transport acts on the element, under whatever is feeding it: none of it drops the stream.
test('bgTransport_WithAStreamAttached_ActsOnTheElementAndKeepsTheStream', () => {
    const { context, background, instances, Hls } = page();
    context.loadBackground(STREAM, true, 0);
    instances[0].emit(Hls.Events.MANIFEST_PARSED);

    context.onBgPause();
    assert.equal(background.pauses, 1);

    context.onBgPlay();
    assert.equal(background.plays, 2);

    context.onBgVolume({ value: 0.5 });
    assert.equal(background.volume, 0.5);

    context.onBgMute({ muted: true, fadeMs: 0 });
    assert.equal(background.volume, 0);

    assert.equal(instances.length, 1);
    assert.equal(instances[0].destroyed, false);
    assert.equal(instances[0].media, background);
});

// A voiceover ad shares this element with a library bed the host paused (#7 in the Dec 16 ads audit):
// the voiceover's load replaces the bed's stream and its end tears the channel down. The host then
// brings the bed back by loading its stream again; nothing left on the page may stand in its way.
const BED = 'http://localhost:5261/media/bed/stream.m3u8';
const VOICE = 'http://localhost:5261/media/voice/stream.m3u8';

/// Bed playing, paused by the host, then a voiceover ad played and stopped on the same element.
function bedPausedUnderAVoiceover({ context, instances, Hls }, voiceStopFadeMs = 0) {
    context.onBgLoad({ url: BED, autoplay: true, fadeInMs: 0 });
    instances[0].emit(Hls.Events.MANIFEST_PARSED);
    context.onBgPause();

    context.onBgLoad({ url: VOICE, autoplay: true, fadeInMs: 0 });
    instances[1].emit(Hls.Events.MANIFEST_PARSED);
    context.onBgStop({ fadeMs: voiceStopFadeMs });
}

test('bedReloadedAfterAVoiceover_LoadedThenPlayed_PlaysOnAFreshStreamAtTheHostsLevel', () => {
    const fixture = page();
    const { context, background, instances, Hls, errors } = fixture;
    bedPausedUnderAVoiceover(fixture);
    assert.equal(instances[1].destroyed, true, 'the voiceover\'s end took the channel down');

    context.onBgLoad({ url: BED, autoplay: false, fadeInMs: 0 });
    instances[2].emit(Hls.Events.MANIFEST_PARSED);
    const playsBefore = background.plays;
    context.onBgPlay();

    assert.equal(instances.length, 3);
    assert.deepEqual(instances.map((i) => i.destroyed), [true, true, false]);
    assert.equal(instances[2].url, BED);
    assert.equal(instances[2].media, background);
    assert.equal(context.backgroundHls, instances[2]);
    assert.equal(background.plays, playsBefore + 1);
    assert.equal(background.volume, 0.8);
    assert.equal(context.backgroundMuted, false);
    assert.deepEqual(errors, []);
});

test('bedReloadedAfterAVoiceover_WithAutoplayAndAFade_RisesToTheHostsLevel', () => {
    const fixture = page();
    const { context, background, instances, Hls, advance } = fixture;
    bedPausedUnderAVoiceover(fixture);

    context.onBgLoad({ url: BED, autoplay: true, fadeInMs: 1000 });
    const playsBefore = background.plays;
    instances[2].emit(Hls.Events.MANIFEST_PARSED);
    advance(1000);

    assert.equal(background.plays, playsBefore + 1);
    assert.equal(background.volume, 0.8);
    assert.equal(instances[2].destroyed, false);
});

// The voiceover's stop fading out when the bed's load arrives: the fade must not take the new bed down.
test('bedReloadedDuringTheVoiceoversFadeOut_IsLeftPlaying', async () => {
    const fixture = page();
    const { context, background, instances, Hls, advance } = fixture;
    bedPausedUnderAVoiceover(fixture, 1000);
    advance(400);

    context.onBgLoad({ url: BED, autoplay: true, fadeInMs: 0 });
    instances[2].emit(Hls.Events.MANIFEST_PARSED);
    advance(1000);
    await new Promise((resolve) => setImmediate(resolve));

    assert.equal(instances[1].destroyed, true, 'the voiceover went with the new load');
    assert.equal(instances[2].destroyed, false, 'the bed is not torn down by the old fade');
    assert.equal(instances[2].media, background);
    assert.equal(background.volume, 0.8);
});
