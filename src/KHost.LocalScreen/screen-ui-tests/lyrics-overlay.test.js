'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, stubCanvas, stubContext2d } = require('./load-screen.js');

/// A frame queue the test runs by hand; ids start at 1, since the overlay reads 0 as "no frame".
function fakeFrames(screen) {
    const pending = new Map();
    let nextId = 1;
    screen.requestAnimationFrame = (callback) => { pending.set(nextId, callback); return nextId++; };
    screen.cancelAnimationFrame = (id) => { pending.delete(id); };
    return {
        get pending() { return pending.size; },
        runOne() {
            const [id, callback] = pending.entries().next().value;
            pending.delete(id);
            callback(0);
        },
    };
}

const words = {
    pages: [{
        showFromSeconds: 0,
        showUntilSeconds: 10,
        lines: [{ syllables: [{ text: 'la', startSeconds: 0, endSeconds: 1 }] }],
    }],
};

test('createLyricsOverlay_LyricsCleared_SchedulesNoMoreFrames', () => {
    const screen = loadScreen();
    const frames = fakeFrames(screen);
    const canvas = stubCanvas();
    const overlay = screen.createLyricsOverlay(canvas, () => 0.5);

    overlay.setLyrics(words);
    frames.runOne();
    frames.runOne();
    assert.equal(frames.pending, 1, 'a held song keeps one frame queued');

    overlay.setLyrics(null);

    assert.equal(frames.pending, 0);
    assert.equal(canvas.hidden, true);
});

test('createLyricsOverlay_NothingHoldingTheSong_WipesOnceThenLeavesTheCanvasAlone', () => {
    const screen = loadScreen();
    const frames = fakeFrames(screen);
    const ctx = stubContext2d();
    let clears = 0;
    let measures = 0;
    ctx.clearRect = () => { clears++; };
    const canvas = stubCanvas();
    canvas.getContext = () => ctx;
    Object.defineProperty(canvas, 'clientWidth', { get() { measures++; return 640; } });
    let songTime = null;
    const overlay = screen.createLyricsOverlay(canvas, () => songTime);

    // Between singers: the last song's words are still held, but no song is.
    overlay.setLyrics(words);
    for (let i = 0; i < 5; i++) frames.runOne();

    assert.equal(clears, 1, 'one wipe, not one a frame');
    assert.equal(measures, 0, 'no layout read a frame');
    assert.equal(frames.pending, 1, 'still watching for the song to start');

    songTime = 0.5;
    frames.runOne();
    assert.ok(measures > 0, 'drawn again once a song holds the clock');
});
