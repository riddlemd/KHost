'use strict';

// player.js startPlayback: the page starts the song, and a start the engine refuses is tried once
// more unless the host has moved the transport since. player.js wires the whole page at its top
// level, so this lifts startPlayback's own source out of it and runs it against stand-ins.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

function lifted(name) {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const match = player.match(new RegExp(`^function ${name}\\([\\s\\S]*?^\\}`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

function constant(name) {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const match = player.match(new RegExp(`^const ${name} = .*;$`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

/// A page whose player refuses or takes each play as the test says, with a timer the test runs.
function page(answers) {
    const timers = [];
    const errors = [];
    const player = {
        paused: true,
        ended: false,
        plays: 0,
        play() {
            this.plays++;
            const answer = answers.shift() ?? 'ok';
            if (answer === 'ok') { this.paused = false; return Promise.resolve(); }
            return Promise.reject(new Error(answer));
        },
    };

    const context = vm.createContext({
        target: () => player,
        reportError: (m) => errors.push(m),
        setTimeout: (fn, ms) => { timers.push({ fn, ms }); return timers.length; },
    });
    vm.runInContext(`${constant('PLAY_RETRY_MS')}\nvar transportMoves = 0;\n${lifted('startPlayback')}`, context);

    const settle = () => new Promise((resolve) => setImmediate(resolve));
    const runTimers = async () => {
        while (timers.length) { timers.shift().fn(); await settle(); }
    };
    const moveTransport = () => vm.runInContext('transportMoves++', context);

    return { context, player, errors, timers, settle, runTimers, moveTransport };
}

test('startPlayback_Taken_PlaysOnceAndReportsNothing', async () => {
    const p = page(['ok']);

    p.context.startPlayback();
    await p.settle();
    await p.runTimers();

    assert.equal(p.player.plays, 1);
    assert.deepEqual(p.errors, []);
});

test('startPlayback_RefusedOnce_TriesAgainAfterAMoment', async () => {
    const p = page(['NotAllowedError: refused', 'ok']);

    p.context.startPlayback();
    await p.settle();
    assert.equal(p.player.plays, 1);
    assert.equal(p.timers[0].ms, vm.runInContext('PLAY_RETRY_MS', p.context));

    await p.runTimers();

    assert.equal(p.player.plays, 2);
    assert.equal(p.player.paused, false);
    assert.match(p.errors[0], /^play: .*refused/);
});

test('startPlayback_RefusedEveryTime_TriesOnlyOnceMore', async () => {
    const p = page(['NotAllowedError: refused', 'NotAllowedError: refused', 'NotAllowedError: refused']);

    p.context.startPlayback();
    await p.settle();
    await p.runTimers();

    assert.equal(p.player.plays, 2);
    assert.equal(p.errors.filter((e) => e.startsWith('play: ')).length, 2, 'each refusal is in the log');
});

// The host paused, stopped, seeked or loaded something else: a retry would undo what it asked for.
test('startPlayback_RefusedAndTheHostMovedOn_LeavesItAlone', async () => {
    const p = page(['AbortError: interrupted by a call to pause()']);

    p.context.startPlayback();
    await p.settle();
    p.moveTransport();
    await p.runTimers();

    assert.equal(p.player.plays, 1);
});

// A refusal that sorted itself out (the element started on its own once it had data).
test('startPlayback_RefusedButPlayingByTheRetry_LeavesItAlone', async () => {
    const p = page(['AbortError: interrupted']);

    p.context.startPlayback();
    await p.settle();
    p.player.paused = false;
    await p.runTimers();

    assert.equal(p.player.plays, 1);
});

// A retry must stand down for anything the host sent since: each transport handler counts as
// the host moving on before it does anything else.
for (const handler of ['onLoad', 'onPlay', 'onPause', 'onStop', 'onSeek']) {
    test(`${handler}_CountsAsTheHostMovingTheTransport`, () => {
        const body = lifted(handler);
        const firstLine = body.split('\n')[1].trim();

        assert.equal(firstLine, 'transportMoves++;');
    });
}
