'use strict';

// The page's visualizer command (player.js onVisualizer): the host's idle visualizer goes to the screen
// chrome, like the idle picture it stands in for, and never down the song's path. Lifted out of
// player.js, which wires the whole page at its top level.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');

function lifted(name) {
    const match = player.match(new RegExp(`^function ${name}\\([\\s\\S]*?^\\}`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

function page() {
    const calls = [];
    const record = (name) => (...args) => { calls.push(name); return true; };
    const context = vm.createContext({
        calls,
        screenChrome: { showIdleVisualizer: record('chrome idle'), songVisualizer: record('chrome song') },
        visualizer: {
            setLook: record('setLook'), show: () => { calls.push('show'); return Promise.resolve(true); },
            hide: record('hide'), setAudio: record('setAudio'),
        },
        loadVisualizerLevels: record('levels'),
        releaseElementTap: record('release'),
        retapVisualizer: record('retap'),
    });
    vm.runInContext(lifted('onVisualizer'), context);
    return { context, calls };
}

test('onVisualizer_Idle_GoesToTheChromeAlone', () => {
    const { context, calls } = page();

    context.onVisualizer({ type: 'visualizer', enabled: true, idle: true, builtIn: 'ambient-bokeh' });

    assert.deepEqual([...calls], ['chrome idle']);
});

test('onVisualizer_ASongs_GoesDownTheSongsPath', () => {
    const { context, calls } = page();

    context.onVisualizer({ type: 'visualizer', enabled: true, builtIn: 'spectrum-bars' });

    assert.equal(calls[0], 'chrome song');
    assert.ok(calls.includes('show'));
    assert.ok(!calls.includes('chrome idle'));
});
