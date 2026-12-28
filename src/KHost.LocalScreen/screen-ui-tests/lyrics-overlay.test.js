'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { loadScreen, plain, stubCanvas, stubContext2d } = require('./load-screen.js');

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
/// lead-in dot's center).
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

// LyricAlignment's numbers, as the host sends them.
const START = 0, CENTER = 1, END = 2;
const box = { x: 100, y: 100, width: 400, height: 40 };

test('createLyricsOverlay_ACenteredLine_SitsInTheMiddleOfItsBoxWhicheverWayItReads', () => {
    // 65.6 wide in a 400 box from 100: the words start 167.2 in.
    for (const rightToLeft of [false, true]) {
        const { texts } = drawnAt(oneLine(box, { rightToLeft, alignment: CENTER }), 1);
        near(Math.min(...texts.map((d) => d.x)), 267.2, `right to left ${rightToLeft}`);
    }
});

test('createLyricsOverlay_AnEndAlignedLine_SitsAgainstTheEdgeItIsReadTowards', () => {
    near(drawnAt(oneLine(box, { alignment: END }), 1).texts[0].x, 434.4, 'left to right, against the right edge');
    near(Math.min(...drawnAt(oneLine(box, { rightToLeft: true, alignment: END }), 1).texts.map((d) => d.x)), 100, 'right to left, against the left edge');
});

test('createLyricsOverlay_ALineShrunkToFitItsBox_FillsItWhateverItsAlignment', () => {
    const narrow = { x: 100, y: 100, width: 40, height: 40 };
    for (const alignment of [CENTER, END]) {
        near(drawnAt(oneLine(narrow, { alignment }), 1).texts[0].x, 100, `alignment ${alignment}`);
    }
});

test('createLyricsOverlay_AnAlignmentItDoesNotKnow_DrawsTheLineAtStart', () => {
    near(drawnAt(oneLine(box, { alignment: 7 }), 1).texts[0].x, 100, 'left to right');
    near(Math.min(...drawnAt(oneLine(box, { rightToLeft: true, alignment: 7 }), 1).texts.map((d) => d.x)), 434.4, 'right to left');
});

test('createLyricsOverlay_ACenteredLinesLeadIn_RunsToTheWordsLeadingEdge', () => {
    // A 20 run from 4s, arriving at 5s: half way, its block (10 wide) is 10 short of the words.
    const leadIn = { startSeconds: 4, x: 80, arriveAtSyllable: 0 };
    const ltr = drawnAt(oneLine(box, { alignment: CENTER, leadIn }), 4.5).blocks[0];
    near(ltr.x + ltr.w / 2, 257.2, 'left to right, into the words\' left end at 267.2');

    const rtl = drawnAt(oneLine(box, { rightToLeft: true, alignment: CENTER, leadIn }), 4.5).blocks[0];
    near(rtl.x + rtl.w / 2, 342.8, 'right to left, into the words\' right end at 332.8');
});

test('createLyricsOverlay_ALeadInOffTheStart_SetsOffNoFurtherOutThanTheBounds', () => {
    // The words start 17.2 into a 100 box at the frame's edge; a 300 run would set off far outside.
    const leadIn = { startSeconds: 4, x: -300, arriveAtSyllable: 0 };
    const edge = { x: 0, y: 100, width: 100, height: 40 };
    const centered = drawnAt(oneLine(edge, { alignment: CENTER, leadIn }), 4).blocks[0];
    near(centered.x + centered.w / 2, 0, 'left to right, from the frame\'s left edge');

    const atStart = drawnAt(oneLine(edge, { alignment: START, leadIn }), 4).blocks[0];
    near(atStart.x + atStart.w / 2, -300, 'a line at its start makes the run as given');

    const rightEdge = { x: 540, y: 100, width: 100, height: 40 };
    const rtl = drawnAt(oneLine(rightEdge, { rightToLeft: true, alignment: CENTER, leadIn: { ...leadIn, x: 240 } }), 4).blocks[0];
    near(rtl.x + rtl.w / 2, 640, 'right to left, from the frame\'s right edge');
});

test('createLyricsOverlay_ACenteredLinesMidLineLeadIn_ShowsItsDotsOverItsSyllable', () => {
    // 'ab' then ' cd', 82 wide, centered from 259: 'cd' inks from 308.2, 32.8 wide.
    const lyrics = oneLine(box, {
        alignment: CENTER,
        leadIn: { startSeconds: 4, x: 80, arriveAtSyllable: 1 },
    });
    lyrics.pages[0].lines[0].syllables = [{ text: 'ab', startSeconds: 7, endSeconds: 8 }, { text: ' cd', startSeconds: 5, endSeconds: 6 }];

    const { dots } = drawnAt(lyrics, 4.5);

    assert.equal(dots.length, 3);
    near(dots.reduce((a, b) => a + b, 0) / 3, 324.6, 'the dots\' middle');
});

// A timing with no frame size gets one fallback frame, the same on the screen as in the burn-in,
// named once per language rather than restated at each use.
test('the fallback frame is named once and matches the burn-in painter', () => {
    const painter = fs.readFileSync(
        path.join(__dirname, '..', '..', 'KHost.Domain', 'Services', 'BurnIn', 'TimedLyricsPainter.cs'), 'utf8');
    const named = painter.match(/DefaultFrameWidth = (\d+), DefaultFrameHeight = (\d+);/);
    assert.ok(named, 'TimedLyricsPainter names its fallback frame');

    assert.deepEqual(plain(loadScreen().$('DEFAULT_FRAME')), { width: Number(named[1]), height: Number(named[2]) });

    const scripts = path.join(__dirname, '..', 'screen-ui');
    for (const name of fs.readdirSync(scripts).filter((f) => f.endsWith('.js') && !f.endsWith('.min.js'))) {
        const source = fs.readFileSync(path.join(scripts, name), 'utf8').replace(/^const DEFAULT_FRAME = .*$/m, '');
        assert.doesNotMatch(source, /\|\|\s*(640|360)\b|width:\s*640\b/, `${name} restates the fallback frame`);
    }
});
