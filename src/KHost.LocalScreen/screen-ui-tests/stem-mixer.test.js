'use strict';

// The stem mixer over a fake AudioContext and fetch: what reaches the network and the audio graph.

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen } = require('./load-screen.js');

class FakeParam {
    constructor(value) {
        this.value = value;
        this.calls = [];
    }

    cancelScheduledValues(at) { this.calls.push(['cancel', at]); }
    setValueAtTime(value, at) { this.calls.push(['set', value, at]); }
    linearRampToValueAtTime(value, at) { this.calls.push(['ramp', value, at]); }
}

/// A page with a fake audio engine and network. Every fetch and decode waits until the test settles it.
function stemPage() {
    const screen = loadScreen();
    const gains = [];
    const fetches = [];
    const decodes = [];
    const reported = [];

    class FakeAudioContext {
        constructor() {
            this.state = 'running';
            this.currentTime = 10;
            this.destination = {};
        }

        createGain() {
            const gain = { gain: new FakeParam(1), connect() {}, disconnect() {} };
            gains.push(gain);
            return gain;
        }

        createBufferSource() { return { connect() {}, disconnect() {}, start() {}, stop() {} }; }
        resume() { return Promise.resolve(); }
        close() { this.state = 'closed'; return Promise.resolve(); }
        decodeAudioData(bytes) { return new Promise((resolve, reject) => decodes.push({ bytes, resolve, reject })); }
    }

    screen.AudioContext = FakeAudioContext;
    screen.AbortController = AbortController;
    screen.fetch = (url, init) => new Promise((resolve, reject) => {
        fetches.push({ url, init, resolve, reject });
        const signal = init && init.signal;
        if (signal) signal.addEventListener('abort', () => reject(new Error('aborted')));
    });

    const mixer = (stems) => screen.createStemMixer(stems, 0, (message) => reported.push(message));
    return { screen, gains, fetches, decodes, reported, mixer };
}

const stem = (role, url, volume = 100) => ({ role, url, volume });
const answered = { ok: true, status: 200, arrayBuffer: async () => new ArrayBuffer(8) };
const settle = () => new Promise((resolve) => setImmediate(resolve));

test('createStemMixer_DestroyedWhileItsStemsDownload_AbortsTheDownloadsAndReportsNothing', async () => {
    const page = stemPage();
    const mixer = page.mixer([stem('Music', 'music.wav'), stem('LeadVocals', 'lead.wav')]);
    await settle();
    assert.equal(page.fetches.length, 2);

    mixer.destroy();
    await settle();

    assert.ok(page.fetches.every((f) => f.init && f.init.signal && f.init.signal.aborted), 'every download aborted');
    assert.deepEqual(page.reported, [], 'a song taken down is not a failure');
});

test('createStemMixer_DestroyedWhileDecoding_KeepsNoneOfTheSong', async () => {
    const page = stemPage();
    const mixer = page.mixer([stem('Music', 'music.wav')]);
    await settle();
    page.fetches[0].resolve(answered);
    for (let i = 0; i < 5 && page.decodes.length === 0; i++) await settle();
    assert.equal(page.decodes.length, 1);

    mixer.destroy();
    page.decodes[0].resolve({ duration: 200 });
    await settle();

    assert.equal(mixer.duration, 0, 'a decode landing after the teardown is dropped');
});

test('createStemMixer_NeverPlayed_WhenAStemFails_ReportsItWithNoUnhandledRejection', async () => {
    const unhandled = [];
    const listener = (reason) => unhandled.push(reason);
    process.on('unhandledRejection', listener);

    try {
        const page = stemPage();
        page.mixer([stem('Music', 'music.wav')]);
        await settle();
        page.fetches[0].resolve({ ok: false, status: 404 });
        for (let i = 0; i < 5; i++) await settle();

        assert.equal(page.reported.length, 1);
        assert.match(page.reported[0], /^stems: /);
        assert.deepEqual(unhandled, []);
    } finally {
        process.off('unhandledRejection', listener);
    }
});

test('setStemVolume_OnAPlayingMix_RampsTheVoiceRatherThanSteppingIt', () => {
    const page = stemPage();
    const mixer = page.mixer([stem('Music', 'music.wav'), stem('LeadVocals', 'lead.wav', 100)]);
    // Made in order: the master, the edge, then one per stem.
    const lead = page.gains[3].gain;
    lead.calls.length = 0;

    assert.equal(mixer.setStemVolume('LeadVocals', null, 40), 1);

    assert.equal(lead.value, 1, 'the level is not stepped');
    assert.deepEqual(lead.calls, [
        ['cancel', 10],
        ['set', 1, 10],
        ['ramp', 0.4, 10 + page.screen.$('LEVEL_RAMP_SECONDS')],
    ]);
});

test('rebuildStemMixer_AfterAWake_PlaysTheStemsAlreadyDecodedWithoutFetchingThemAgain', async () => {
    const page = stemPage();
    const mixer = page.mixer([stem('Music', 'music.wav'), stem('LeadVocals', 'lead.wav')]);
    await settle();
    for (const f of page.fetches) f.resolve(answered);
    for (let i = 0; i < 5 && page.decodes.length < 2; i++) await settle();
    page.decodes.forEach((d, i) => d.resolve({ duration: 200 + i }));
    for (let i = 0; i < 5 && mixer.readyState !== 4; i++) await settle();
    assert.equal(mixer.readyState, 4);

    const create = (stems, buffers) => page.screen.createStemMixer(stems, 0, (m) => page.reported.push(m), 1, buffers);
    const rebuilt = await page.screen.rebuildStemMixer(mixer, create, () => true);
    await settle();

    assert.equal(page.fetches.length, 2, 'nothing downloaded again');
    assert.equal(page.decodes.length, 2, 'nothing decoded again');
    assert.equal(rebuilt.mixer.readyState, 4, 'ready at once');
    assert.equal(rebuilt.mixer.duration, 201);
});
