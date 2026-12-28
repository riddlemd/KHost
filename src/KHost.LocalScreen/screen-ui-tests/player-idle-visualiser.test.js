'use strict';

// The page's visualiser command (player.js onVisualiser): the host's idle visualiser goes to the screen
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
        screenChrome: { showIdleVisualiser: record('chrome idle'), songVisualiser: record('chrome song') },
        visualiser: {
            setLook: record('setLook'), show: () => { calls.push('show'); return Promise.resolve(true); },
            hide: record('hide'), setAudio: record('setAudio'),
        },
        loadVisualiserLevels: record('levels'),
        releaseElementTap: record('release'),
        retapVisualiser: record('retap'),
    });
    vm.runInContext(lifted('onVisualiser'), context);
    return { context, calls };
}

test('onVisualiser_Idle_GoesToTheChromeAlone', () => {
    const { context, calls } = page();

    context.onVisualiser({ type: 'visualiser', enabled: true, idle: true, builtIn: 'ambient-bokeh' });

    assert.deepEqual([...calls], ['chrome idle']);
});

test('onVisualiser_ASongs_GoesDownTheSongsPath', () => {
    const { context, calls } = page();

    context.onVisualiser({ type: 'visualiser', enabled: true, builtIn: 'spectrum-bars' });

    assert.equal(calls[0], 'chrome song');
    assert.ok(calls.includes('show'));
    assert.ok(!calls.includes('chrome idle'));
});
