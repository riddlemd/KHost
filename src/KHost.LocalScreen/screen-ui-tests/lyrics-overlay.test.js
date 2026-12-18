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

// ---- Where a line's words sit in its box ---------------------------------------------------

/// The size in a canvas font string.
const fontPx = (font) => Number((/([\d.]+)px/.exec(font) || [0, 10])[1]);

/// One frame of `lyrics` at `t` on a 640x360 canvas, so a timing unit is a pixel. Every character
/// measures half the font's size, so a line shrunk to fit measures the box. Answers each fillText
/// (text, x), each fillRect (a line-start lead-in's block: its left and width) and each arc (a
/// lead-in dot's centre).
function drawnAt(lyrics, t) {
    const screen = loadScreen();
    const frames = fakeFrames(screen);
    const state = { font: '10px sans-serif' };
    const texts = [], blocks = [], dots = [];
    const ctx = new Proxy({}, {
        get(_, key) {
            if (key === 'font') return state.font;
            if (key === 'measureText') return (text) => ({ width: fontPx(state.font) * 0.5 * String(text).length });
            if (key === 'fillText') return (text, x) => { texts.push({ text, x }); };
            if (key === 'fillRect') return (x, y, w) => { blocks.push({ x, w }); };
            if (key === 'arc') return (x) => { dots.push(x); };
            return () => {};
        },
        set(_, key, value) { if (key === 'font') state.font = value; return true; },
    });
    const canvas = stubCanvas();
    canvas.getContext = () => ctx;
    const overlay = screen.createLyricsOverlay(canvas, () => t);
    overlay.setLyrics(lyrics);
    frames.runOne();
    return { texts, blocks, dots };
}

/// One line at `box` (height 40: a 32.8px font, 16.4px a character) singing 'ab' then 'cd' from 5s.
function oneLine(box, { rightToLeft = false, ...line } = {}) {
    return {
        bounds: { x: 0, y: 0, width: 640, height: 360 },
        isRightToLeft: rightToLeft,
        pages: [{
            showFromSeconds: 0,
            showUntilSeconds: 10,
            lines: [{
                position: box,
                syllables: [{ text: 'ab', startSeconds: 5, endSeconds: 6 }, { text: 'cd', startSeconds: 6, endSeconds: 7 }],
                ...line,
            }],
        }],
    };
}

const near = (actual, expected, what) => assert.ok(Math.abs(actual - expected) < 1e-6, `${what}: ${actual}, expected ${expected}`);

test('createLyricsOverlay_LeftToRight_LaysTheLineFromItsBoxsLeftEdge', () => {
    const { texts } = drawnAt(oneLine({ x: 100, y: 100, width: 400, height: 40 }), 1);

    near(texts[0].x, 100, 'first syllable');
    near(texts[1].x, 132.8, 'second syllable');
});

test('createLyricsOverlay_RightToLeft_LaysTheLineAgainstItsBoxsRightEdge', () => {
    // As the host's painter lays it, and where a line-start lead-in arrives: the words end on the
    // box's right edge, 500, and start 65.6 before it.
    const { texts } = drawnAt(oneLine({ x: 100, y: 100, width: 400, height: 40 }, { rightToLeft: true }), 1);

    near(Math.min(...texts.map((d) => d.x)), 434.4, 'the line\'s left end');
});
