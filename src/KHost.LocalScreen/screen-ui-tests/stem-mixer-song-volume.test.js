'use strict';

// The song volume on the page's own mix: a gain on the summed voices, through a limiter only while
// boosted, carried over a wake's rebuild, and moved by the host's song-volume message.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadScreen } = require('./load-screen.js');

class FakeParam {
    constructor(value) {
        this.value = value;
        this.calls = [];
    }

    cancelScheduledValues(at) { this.calls.push(['cancel', at]); }
    setValueAtTime(value, at) { this.value = value; this.calls.push(['set', value, at]); }
    linearRampToValueAtTime(value, at) { this.calls.push(['ramp', value, at]); }
}

/// A node that remembers what it feeds, so the route through the graph can be read back.
function node(kind, extra = {}) {
    return {
        kind,
        outputs: [],
        connect(to) { this.outputs.push(to); },
        disconnect() { this.outputs = []; },
        ...extra,
    };
}

function songPage() {
    const screen = loadScreen();
    const gains = [];
    const compressors = [];

    class FakeAudioContext {
        constructor() {
            this.state = 'running';
            this.currentTime = 10;
            this.destination = node('destination');
        }

        createGain() {
            const gain = node('gain', { gain: new FakeParam(1) });
            gains.push(gain);
            return gain;
        }

        createDynamicsCompressor() {
            const compressor = node('compressor', {
                threshold: new FakeParam(-24), knee: new FakeParam(30), ratio: new FakeParam(12),
                attack: new FakeParam(0.003), release: new FakeParam(0.25),
            });
            compressors.push(compressor);
            return compressor;
        }

        createBufferSource() { return node('source', { start() {}, stop() {} }); }
        resume() { return Promise.resolve(); }
        close() { this.state = 'closed'; return Promise.resolve(); }
        decodeAudioData() { return new Promise(() => {}); }
    }

    screen.AudioContext = FakeAudioContext;
    screen.AbortController = AbortController;
    screen.fetch = () => new Promise(() => {});

    const stems = [{ role: 'Music', url: 'm.wav', volume: 100 }, { role: 'LeadVocals', url: 'l.wav', volume: 40 }];
    const mixer = (songVolume) => screen.createStemMixer(stems, 0, () => {}, 1, null, null, songVolume);

    // Made in order: the master, the edge, one per stem, then the song's own gain.
    const master = () => gains[0];
    const song = () => gains[gains.length - 1];
    return { screen, gains, compressors, mixer, master, song };
}

test('createStemMixer_NoSongVolumeGiven_PlaysTheFileAsItIs_StraightToTheMaster', () => {
    const page = songPage();
    page.screen.createStemMixer([{ role: 'Music', url: 'm.wav', volume: 100 }], 0, () => {});

    assert.equal(page.song().gain.value, 1);
    assert.deepEqual(page.song().outputs, [page.master()]);
    assert.equal(page.compressors.length, 0, 'nothing to limit at the file\'s own level');
});

test('createStemMixer_TheEdgeFeedsTheSongGain_SoTheStartFadeStillShapesIt', () => {
    const page = songPage();
    page.mixer(100);

    assert.deepEqual(page.gains[1].outputs, [page.song()]);
});

test('createStemMixer_TurnedDown_IsAGainAlone', () => {
    const page = songPage();
    const mixer = page.mixer(50);

    assert.equal(page.song().gain.value, 0.5);
    assert.deepEqual(page.song().outputs, [page.master()]);
    assert.equal(page.compressors.length, 0);
    assert.equal(mixer.songVolume, 50);
});

test('createStemMixer_Boosted_GoesThroughALimiterJustUnderFullScale', () => {
    const page = songPage();
    page.mixer(150);

    assert.equal(page.song().gain.value, 1.5);
    assert.equal(page.compressors.length, 1);
    const limiter = page.compressors[0];
    assert.deepEqual(page.song().outputs, [limiter]);
    assert.deepEqual(limiter.outputs, [page.master()]);
    assert.ok(Math.abs(limiter.threshold.value - 20 * Math.log10(0.977)) < 1e-9);
    assert.equal(limiter.ratio.value, 20);
    assert.equal(limiter.knee.value, 0);
});

test('createStemMixer_IsHeldToTheHostsRange', () => {
    const page = songPage();
    page.mixer(900);

    assert.equal(page.song().gain.value, 2);
});

test('setSongVolume_RampsRatherThanStepping', () => {
    const page = songPage();
    const mixer = page.mixer(100);
    page.song().gain.calls.length = 0;

    mixer.setSongVolume(60);

    assert.deepEqual(page.song().gain.calls, [
        ['cancel', 10],
        ['set', 1, 10],
        ['ramp', 0.6, 10 + page.screen.$('LEVEL_RAMP_SECONDS')],
    ]);
    assert.equal(mixer.songVolume, 60);
});

test('setSongVolume_IntoABoost_PutsTheLimiterIn_AndOutOfOne_TakesItOut', () => {
    const page = songPage();
    const mixer = page.mixer(100);

    mixer.setSongVolume(140);
    assert.deepEqual(page.song().outputs, [page.compressors[0]]);

    mixer.setSongVolume(100);
    assert.deepEqual(page.song().outputs, [page.master()]);

    mixer.setSongVolume(180);
    assert.equal(page.compressors.length, 1, 'the one limiter is used again');
    assert.deepEqual(page.song().outputs, [page.compressors[0]]);
});

test('snapshot_CarriesTheSongVolume_SoAWakesRebuildKeepsIt', async () => {
    const page = songPage();
    const mixer = page.mixer(130);

    assert.equal(mixer.snapshot().songVolume, 130);

    let given = null;
    const create = (stems, buffers, pieces, songVolume) => {
        given = songVolume;
        return page.screen.createStemMixer(stems, 0, () => {}, 1, buffers, pieces, songVolume);
    };
    await page.screen.rebuildStemMixer(mixer, create, () => true);

    assert.equal(given, 130);
});

function onSongVolumeSource() {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const match = player.match(/^function onSongVolume\(message\) \{[\s\S]*?^\}/m);
    if (!match) throw new Error('onSongVolume not found in player.js');
    return { player, handler: match[0] };
}

test('player_RoutesTheSongVolumeMessage', () => {
    const { player } = onSongVolumeSource();

    assert.match(player, /'song-volume': onSongVolume,/);
});

test('player_LoadsStemsAtTheSongVolumeTheHostSent', () => {
    const { player } = onSongVolumeSource();

    assert.match(player, /createStemMixer\(message\.stems,[\s\S]*?message\.songVolume[\s\S]*?\);/);
});

test('onSongVolume_MovesTheMix_OrSaysThereIsNone', () => {
    const { handler } = onSongVolumeSource();
    const moved = [];
    const reported = [];
    const context = vm.createContext({
        stemMixer: { setSongVolume: (v) => moved.push(v) },
        reportError: (m) => reported.push(m),
        Number,
    });
    vm.runInContext(handler, context);

    context.onSongVolume({ volume: 120 });
    assert.deepEqual(moved, [120]);

    context.stemMixer = null;
    context.onSongVolume({ volume: 80 });
    assert.deepEqual(reported, ['song-volume with no stems playing']);
});
