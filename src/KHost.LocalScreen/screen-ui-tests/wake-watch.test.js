'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen } = require('./load-screen.js');

/// A wake watch on two settable clocks and a settable page visibility.
function watch({ hidden = false } = {}) {
    const screen = loadScreen();
    let wall = 0;
    let mono = 0;
    const page = { hidden };
    const wakes = [];
    const tick = screen.createWakeWatch((ms) => wakes.push(ms), {
        wallNow: () => wall,
        monoNow: () => mono,
        hidden: () => page.hidden,
    });
    return {
        wakes,
        page,
        /// Both clocks run on: the page was awake, its timer just late.
        late(ms) { wall += ms; mono += ms; tick(); },
        /// Only the wall clock runs on: the machine slept.
        asleep(ms) { wall += ms; mono += 1000; tick(); },
    };
}

/// Chromium wakes a hidden, silent page's timers only once a minute, a few ms past it: that is
/// throttling, not the machine waking, and rebuilding the audio for it was pointless.
test('createWakeWatch_AHiddenPagesOnceAMinuteTick_IsNotAWake', () => {
    const { wakes, late } = watch({ hidden: true });
    late(1000);
    late(60004);
    late(60010);
    assert.equal(wakes.length, 0);
});

test('createWakeWatch_AVisiblePageStalledOverAMinute_StillCountsAsAWake', () => {
    // For an engine whose page clock counts sleep: a visible page playing nothing is never
    // throttled that hard, so a gap this long there is the machine.
    const { wakes, late } = watch({ hidden: false });
    late(1000);
    late(60004);
    assert.equal(wakes.length, 1);
});

test('createWakeWatch_AHiddenPageOnAMachineThatSlept_StillWakes', () => {
    const { wakes, asleep } = watch({ hidden: true });
    asleep(30 * 60 * 1000);
    assert.deepEqual(wakes, [30 * 60 * 1000]);
});

test('createWakeWatch_ByDefault_ReadsWhetherThePageIsHidden', () => {
    const screen = loadScreen();
    let wall = 0;
    let mono = 0;
    const wakes = [];
    screen.document.hidden = true;
    const tick = screen.createWakeWatch((ms) => wakes.push(ms), { wallNow: () => wall, monoNow: () => mono });
    wall += 60004; mono += 60004; tick();
    assert.equal(wakes.length, 0);
});
