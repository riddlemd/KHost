'use strict';

// This computer's own sound in the page (system-audio.js): asked for only when the screen process
// says it can listen, its chunks played back to back into one node that leads only to the visualizer.

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen } = require('./load-screen.js');

const decodeBase64 = (text) => new Uint8Array(Buffer.from(text, 'base64'));

/// A chunk as the screen process sends it: interleaved left/right 16-bit samples, in base64.
function chunk(pairs, rate = 24000) {
    const bytes = Buffer.alloc(pairs.length * 4);
    pairs.forEach(([left, right], i) => {
        bytes.writeInt16LE(left, i * 4);
        bytes.writeInt16LE(right, i * 4 + 2);
    });
    return { type: 'system-audio-chunk', rate, data: bytes.toString('base64') };
}

/// An audio context that records what is built and scheduled on it.
function fakeContext() {
    const context = {
        currentTime: 10,
        destination: { name: 'speakers' },
        gains: [],
        sources: [],
        closed: false,
        resume: () => Promise.resolve(),
        close() { this.closed = true; return Promise.resolve(); },
        createGain() {
            const gain = { connections: [], connect(to) { this.connections.push(to); } };
            context.gains.push(gain);
            return gain;
        },
        createBuffer(channels, length, rate) {
            const data = Array.from({ length: channels }, () => new Float32Array(length));
            return { channels, length, rate, getChannelData: (i) => data[i] };
        },
        createBufferSource() {
            const source = { buffer: null, connections: [], startedAt: null, connect(to) { this.connections.push(to); }, start(at) { this.startedAt = at; } };
            context.sources.push(source);
            return source;
        },
    };
    return context;
}

function systemAudio() {
    const screen = loadScreen();
    const sent = [];
    const contexts = [];
    const changes = [];
    const audio = screen.createSystemAudio({
        createContext: () => { const c = fakeContext(); contexts.push(c); return c; },
        send: (message) => sent.push(message),
        decodeBase64,
    });
    audio.onChange(() => changes.push('changed'));
    return { screen, audio, sent, contexts, changes };
}

const asks = (sent) => sent.map((m) => `${m.type}:${m.listen}`);

// ---- Given the screen process cannot listen ----

test('listen_WhenNotAvailable_AsksNothing_AndHandsOutNoNode', () => {
    const { audio, sent, contexts } = systemAudio();

    assert.equal(audio.listen(), null);
    assert.deepEqual([sent.length, contexts.length], [0, 0], 'no request and no audio context');
});

// ---- Given it can ----

test('listen_WhenAvailable_HandsOutOneNode', () => {
    const { audio } = systemAudio();
    audio.setAvailable({ type: 'system-audio', available: true });

    const first = audio.listen();
    const second = audio.listen();

    assert.equal(second.node, first.node);
    assert.equal(second.context, first.context);
});

test('listen_AskedAgainWhileListening_AsksTheScreenProcessAgain', () => {
    // The screen process drops the ask on a song's play, even one the page never drew (a load that
    // failed), so the next ask must reach it or the look stays deaf.
    const { audio, sent } = systemAudio();
    audio.setAvailable({ type: 'system-audio', available: true });

    audio.listen();
    audio.listen();

    assert.deepEqual(asks(sent), ['system-audio-listen:true', 'system-audio-listen:true']);
});

test('listen_TheNodeLeadsNowhere_NeverToTheSpeakers', () => {
    const { audio, contexts } = systemAudio();
    audio.setAvailable({ available: true });

    audio.listen();
    audio.receive(chunk([[1, 2]]));

    assert.deepEqual(contexts[0].gains[0].connections, []);
});

test('release_WhileListening_TellsTheScreenProcessToStop', () => {
    const { audio, sent } = systemAudio();
    audio.setAvailable({ available: true });
    audio.listen();

    audio.release();
    audio.release();

    assert.deepEqual(asks(sent), ['system-audio-listen:true', 'system-audio-listen:false']);
});

test('release_WhenNotListening_SendsNothing', () => {
    const { audio, sent } = systemAudio();
    audio.setAvailable({ available: true });

    audio.release();

    assert.deepEqual(sent, []);
});

test('setAvailable_GoingAway_WhileListening_LetsGo_AndTellsWhoListens', () => {
    const { audio, sent, changes } = systemAudio();
    audio.setAvailable({ available: true });
    audio.listen();

    audio.setAvailable({ available: false });

    assert.deepEqual(asks(sent).at(-1), 'system-audio-listen:false');
    assert.equal(audio.listening, false);
    assert.deepEqual(changes, ['changed', 'changed']);
});

test('setAvailable_TheSameAgain_TellsNobody', () => {
    const { audio, changes } = systemAudio();
    audio.setAvailable({ available: true });

    audio.setAvailable({ available: true });

    assert.deepEqual(changes, ['changed']);
});

// ---- Given chunks arrive ----

test('receive_PlaysTheChunksBackToBack_IntoTheNode', () => {
    const { audio, contexts } = systemAudio();
    audio.setAvailable({ available: true });
    const { node } = audio.listen();

    audio.receive(chunk(Array(240).fill([0, 0])));
    audio.receive(chunk(Array(240).fill([0, 0])));

    const [first, second] = contexts[0].sources;
    assert.equal(first.connections[0], node);
    assert.ok(Math.abs(first.startedAt - (10 + 0.06)) < 1e-9, `first at ${first.startedAt}`);
    assert.ok(Math.abs(second.startedAt - (10 + 0.06 + 0.01)) < 1e-9, `second at ${second.startedAt}`);
});

test('receive_AfterAnotherAskWhileListening_KeepsTheChunksBackToBack', () => {
    const { audio, contexts } = systemAudio();
    audio.setAvailable({ available: true });
    audio.listen();
    audio.receive(chunk(Array(240).fill([0, 0])));

    audio.listen();
    audio.receive(chunk(Array(240).fill([0, 0])));

    const [first, second] = contexts[0].sources;
    assert.ok(Math.abs(second.startedAt - (first.startedAt + 0.01)) < 1e-9, `second at ${second.startedAt}`);
});

test('receive_DecodesLeftAndRight_AtTheChunksOwnRate', () => {
    const { audio, contexts } = systemAudio();
    audio.setAvailable({ available: true });
    audio.listen();

    audio.receive(chunk([[16384, -16384], [-32768, 0]], 22050));

    const buffer = contexts[0].sources[0].buffer;
    assert.deepEqual([buffer.rate, buffer.length], [22050, 2]);
    assert.deepEqual([...buffer.getChannelData(0)], [0.5, -1]);
    assert.deepEqual([...buffer.getChannelData(1)], [-0.5, 0]);
});

test('receive_AfterTheScheduleFellBehind_StartsAgainJustAhead', () => {
    const { audio, contexts } = systemAudio();
    audio.setAvailable({ available: true });
    audio.listen();
    audio.receive(chunk(Array(240).fill([0, 0])));

    contexts[0].currentTime = 20;
    audio.receive(chunk(Array(240).fill([0, 0])));

    assert.ok(Math.abs(contexts[0].sources[1].startedAt - 20.06) < 1e-9);
});

test('receive_WhileNotListening_PlaysNothing', () => {
    const { audio, contexts } = systemAudio();
    audio.setAvailable({ available: true });
    audio.listen();
    audio.release();

    audio.receive(chunk([[1, 1]]));

    assert.equal(contexts[0].sources.length, 0);
});

// ---- Given the computer slept ----

test('rebuildAfterWake_WhileListening_HandsOutAFreshNode_WithoutLettingGo', () => {
    const { audio, sent, contexts, changes } = systemAudio();
    audio.setAvailable({ available: true });
    const before = audio.listen();

    audio.rebuildAfterWake();
    const after = audio.listen();

    assert.equal(contexts[0].closed, true);
    assert.notEqual(after.node, before.node);
    assert.ok(!asks(sent).includes('system-audio-listen:false'), 'the capture runs on through the wake');
    assert.deepEqual(changes, ['changed', 'changed']);
});
