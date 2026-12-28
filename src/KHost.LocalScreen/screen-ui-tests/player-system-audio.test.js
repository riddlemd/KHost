'use strict';

// The page's wiring of this computer's sound (player.js): the screen process's two messages reach
// system-audio.js, and a wake rebuilds its context. player.js wires the whole page at its top level, so
// these read its source, as the C# page tests do.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');

function block(start) {
    const match = player.match(new RegExp(`^${start}[\\s\\S]*?^\\}\\);?$`, 'm'));
    if (!match) throw new Error(`${start} not found in player.js`);
    return match[0];
}

test('commandHandlers_SystemAudio_TellsThePageWhetherItMayAsk', () => {
    assert.match(block('const commandHandlers = \\{'), /'system-audio': systemAudio\.setAvailable,/);
});

test('commandHandlers_SystemAudioChunk_IsPlayedIntoTheNode', () => {
    assert.match(block('const commandHandlers = \\{'), /'system-audio-chunk': systemAudio\.receive,/);
});

test('screenChrome_IsHandedTheComputersSound', () => {
    assert.match(block('const screenChrome = createScreenChrome\\(\\{'), /^\s+systemAudio,$/m);
});

test('watchForWake_RebuildsTheComputersSound', () => {
    assert.match(block('const watchForWake = createWakeWatch\\('), /systemAudio\.rebuildAfterWake\(\);/);
});
