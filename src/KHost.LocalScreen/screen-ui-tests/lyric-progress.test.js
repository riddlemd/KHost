'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, plain } = require('./load-screen.js');

/// Just enough of a DOM for the progress: elements that hold children, styles and data, and a 2D
/// context that records the fills it was asked for. `made` holds every element, on the page or off.
function fakeDoc() {
    const made = [];
    function element(tag) {
        const style = {
            setProperty(name, value) { this[name] = value; },
            removeProperty(name) { delete this[name]; },
        };
        const made1 = {
            tagName: tag,
            children: [],
            dataset: {},
            hidden: false,
            textContent: '',
            className: '',
            style,
            width: 0,
            height: 0,
            clientWidth: 1280,
            clientHeight: 720,
            fills: [],
            appendChild(child) { this.children.push(child); return child; },
            getContext() {
                const fills = this.fills;
                return new Proxy({}, {
                    get(target, key) {
                        if (key in target) return target[key];
                        if (key === 'measureText') return (text) => ({ width: String(text).length * 10 });
                        if (key === 'fill') return () => fills.push(target.fillStyle);
                        // As the browser does: stamping a canvas with no pixels throws.
                        if (key === 'drawImage') return (image) => {
                            if (!image.width || !image.height) throw new Error("Failed to execute 'drawImage': a canvas element with a width or height of 0");
                        };
                        return () => {};
                    },
                    set(target, key, value) { target[key] = value; return true; },
                });
            },
        };
        made.push(made1);
        return made1;
    }
    return { createElement: element, made };
}

function progressOn(screen, clockAt) {
    const doc = fakeDoc();
    const layer = doc.createElement('div');
    const frames = [];
    let t = clockAt;
    const progress = screen.createLyricProgress(layer, () => t, {
        doc,
        requestFrame: (f) => { frames.push(f); return frames.length; },
        now: () => 0,
        pixelRatio: () => 1,
    });
    const [canvas, box] = layer.children;
    // Every fill drawn, on the bars or on the off-page layer stamped onto them.
    const fills = () => doc.made.flatMap((made) => made.fills);
    return { progress, canvas, box, frames, fills, setClock(at) { t = at; } };
}

const duet = {
    mode: 'bars',
    lastWordSeconds: 150,
    durationSeconds: 200,
    lanes: [
        { color: '#0080ff', spans: [{ start: 10, end: 20 }, { start: 140, end: 150 }] },
        { color: null, spans: [{ start: 60, end: 70 }] },
    ],
};

const outro = { mode: 'outro', lastWordSeconds: 150, durationSeconds: 165, lanes: [] };

test('lyricProgressPhase_Outro_ShowsOnlyAfterTheLastWordSettlesAndBeforeTheEnd', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressPhase(100, outro), 'none', 'still singing');
    assert.equal(screen.lyricProgressPhase(150.2, outro), 'none', 'a held last note is still the song');
    assert.equal(screen.lyricProgressPhase(151, outro), 'outro');
    assert.equal(screen.lyricProgressPhase(165, outro), 'none', 'the song is over');
    assert.equal(screen.lyricProgressPhase(null, outro), 'none', 'nothing is holding the song');
});

test('lyricProgressPhase_Bars_ShowFromTheLeadInToTheEnd', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressPhase(-2, duet), 'bars', 'a lead-in hold runs the clock below zero');
    assert.equal(screen.lyricProgressPhase(190, duet), 'bars', 'the outro is part of the bar');
    assert.equal(screen.lyricProgressPhase(10, { ...duet, lanes: [] }), 'none', 'nothing to draw');
    assert.equal(screen.lyricProgressPhase(10, { ...duet, durationSeconds: null }), 'none', 'a timeline needs both ends');
});

test('lyricProgressPhase_NoProgressOrAModeItDoesNotKnow_ShowsNothing', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressPhase(10, null), 'none');
    assert.equal(screen.lyricProgressPhase(10, { ...duet, mode: 'off' }), 'none');
});

test('lyricProgressSecondsLeft_CountsWholeSecondsDownToTheEnd', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressSecondsLeft(150.5, outro), 15);
    assert.equal(screen.lyricProgressSecondsLeft(170, outro), 0);
    assert.equal(screen.lyricProgressSecondsLeft(150, { ...outro, durationSeconds: null }), null);
});

test('lyricProgressOutroLeft_RunsFromFullAtTheLastWordToEmptyAtTheEnd', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressOutroLeft(150, outro), 1);
    assert.equal(screen.lyricProgressOutroLeft(157.5, outro), 0.5);
    assert.equal(screen.lyricProgressOutroLeft(165, outro), 0);
    assert.equal(screen.lyricProgressOutroLeft(150, { ...outro, durationSeconds: null }), null);
});

test('lyricProgressLaneBand_BandsLanesAsTheConsoleDoes', () => {
    const screen = loadScreen();

    assert.deepEqual(plain(screen.lyricProgressLaneBand(0, 1)), { y: 0.25, height: 0.5 });
    const second = plain(screen.lyricProgressLaneBand(1, 2));
    assert.ok(Math.abs(second.y - 0.575) < 1e-9 && Math.abs(second.height - 0.35) < 1e-9, JSON.stringify(second));
});

test('createLyricProgress_Bars_DrawsEveryLaneAndNoOutroBox', () => {
    const screen = loadScreen();
    const { progress, canvas, box, fills } = progressOn(screen, 65);

    progress.set(duet);

    assert.equal(canvas.hidden, false);
    assert.equal(box.dataset.on, 'false');
    assert.ok(fills().includes('#0080ff'), 'the first singer in their colour');
    assert.ok(fills().includes('#8558fa'), "a singer with no colour takes the screen's own");
});

/// The words can arrive while the bar's row is still put away with no width (a song the page mixes
/// itself has a clock before it plays). Drawing then must not throw: a throw ends the words'
/// handler too, and the bar never comes up for that song.
test('createLyricProgress_Bars_InARowWithNoWidthYet_DrawsNothingAndThrowsNothing', () => {
    const screen = loadScreen();
    const doc = fakeDoc();
    const parked = doc.createElement('div');
    parked.clientWidth = 0;
    const frames = [];
    const progress = screen.createLyricProgress(parked, () => 0, {
        doc, requestFrame: (f) => { frames.push(f); return frames.length; }, now: () => 0, pixelRatio: () => 1,
    });

    assert.doesNotThrow(() => progress.set(duet));

    // Placed: the row now has its width, and the next frame draws the lanes.
    parked.clientWidth = 1280;
    for (const frame of frames.splice(0)) frame(100);
    assert.ok(doc.made.flatMap((made) => made.fills).includes('#0080ff'), 'the lanes draw once the row has room');
});

test('createLyricProgress_Bars_DrawTheLanesOnceAndOnlyThePlayheadEachTick', () => {
    const screen = loadScreen();
    const { progress, fills, setClock } = progressOn(screen, 65);
    progress.set(duet);
    const lanesDrawn = () => fills().filter((f) => f === '#0080ff').length;
    const once = lanesDrawn();

    setClock(66);
    progress.tick();
    setClock(67);
    progress.tick();

    assert.equal(lanesDrawn(), once, 'the lanes stand still while the song plays');
    assert.equal(fills().filter((f) => f === '#ffffff').length, 3, 'the playhead moves every tick');

    progress.setColours({ sung: '#ff00aa' });
    progress.tick();
    assert.ok(fills().includes('#ff00aa'), 'a new sung colour draws the lanes again');
});

test('createLyricProgress_Bars_ALaneWithNoColourTakesTheVenuesSungColour', () => {
    const screen = loadScreen();
    const { progress, fills } = progressOn(screen, 65);

    progress.setColours({ sung: '#ff00aa' });
    progress.set(duet);

    assert.ok(fills().includes('#ff00aa'));
});

test('createLyricProgress_Outro_PutsTheBoxUpWithTheTimeLeftOnceTheWordsAreDone', () => {
    const screen = loadScreen();
    const { progress, canvas, box, setClock } = progressOn(screen, 100);

    progress.set(outro);
    assert.equal(box.dataset.on, 'false', 'not while singing');

    setClock(151);
    progress.tick();

    assert.equal(box.dataset.on, 'true');
    assert.equal(canvas.hidden, true, 'no bars in outro mode');
    const [row] = box.children;
    const [label, left] = row.children;
    assert.equal(label.textContent, '\u266a Outro');
    assert.equal(left.textContent, '0:14');
});

test('createLyricProgress_OutroWithNoSongLength_ShowsNoCountdown', () => {
    const screen = loadScreen();
    const { progress, box } = progressOn(screen, 151);

    progress.set({ ...outro, durationSeconds: null });

    const [row, meter] = box.children;
    assert.equal(box.dataset.on, 'true');
    assert.equal(row.children[1].hidden, true);
    assert.equal(meter.hidden, true);
});

test('createLyricProgress_BesideTheMarquee_SitsCloserInFromTheBand', () => {
    const screen = loadScreen();
    const { progress, canvas } = progressOn(screen, 10);

    progress.set(duet);
    assert.equal(canvas.style.bottom, `${720 * 0.028}px`, 'a bare edge');

    progress.place({ besideMarquee: true });

    // 720 high: from the band's outer side, which is the marquee's inner edge, half the bare edge's gap.
    assert.equal(canvas.style.bottom, `${720 * 0.014}px`);
    assert.equal(canvas.style.top, '');
});

test('createLyricProgress_AtTheTop_SitsAgainstTheTopEdge', () => {
    const screen = loadScreen();
    const { progress, canvas } = progressOn(screen, 10);

    progress.set(duet);
    progress.place({ edge: 'top' });

    assert.equal(canvas.style.top, `${720 * 0.028}px`);
    assert.equal(canvas.style.bottom, '');
});

test('createLyricProgress_Placed_DrawsAtTheLayoutsEdgeAndSize', () => {
    const screen = loadScreen();
    const { progress, canvas } = progressOn(screen, 10);
    progress.set(duet);
    progress.place({ edge: 'top', size: 'extra-large' });

    assert.equal(canvas.style.top, `${720 * 0.028}px`);
    assert.equal(canvas.style.height, `${720 * 0.084}px`, 'extra large has a bar of its own');

    progress.place({});
    assert.equal(canvas.style.bottom, `${720 * 0.028}px`, 'unplaced, it is the bottom row\'s at medium');
    assert.equal(canvas.style.height, `${720 * 0.042}px`);
});

test('createLyricProgress_Placed_TellsTheStylesheetTheBandItShares', () => {
    const screen = loadScreen();
    const doc = fakeDoc();
    const layer = doc.createElement('div');
    const progress = screen.createLyricProgress(layer, () => 10, { doc, requestFrame: () => 1, now: () => 0, pixelRatio: () => 1 });

    progress.set(duet);
    progress.place({ edge: 'top', size: 'small', besideMarquee: true });
    assert.deepEqual([layer.dataset.bars, layer.dataset.besideMarquee, layer.dataset.marqueeInside], ['top', 'true', undefined]);

    progress.place({ edge: 'top', marqueeInside: true });
    assert.deepEqual([layer.dataset.bars, layer.dataset.besideMarquee, layer.dataset.marqueeInside], ['top', undefined, 'true'],
        'the marquee between the bar and the words keeps the words off instead');

    progress.place({ edge: 'bottom' });
    assert.deepEqual([layer.dataset.bars, layer.dataset.besideMarquee, layer.dataset.marqueeInside], ['bottom', undefined, undefined]);
    assert.equal(layer.dataset.size, undefined, 'the size step is the layout\'s attribute, not the bar\'s');
});

test('createLyricProgress_OutroBox_GoesInTheWordsAreaAtTheBarsEdge', () => {
    const screen = loadScreen();
    const doc = fakeDoc();
    const band = doc.createElement('div');
    const words = doc.createElement('div');
    const progress = screen.createLyricProgress(band, () => 151, { doc, boxLayer: words, requestFrame: () => 1, now: () => 0, pixelRatio: () => 1 });

    progress.set(outro);
    progress.place({ edge: 'top' });

    assert.deepEqual(band.children.map((c) => c.className), ['kh-progress__bars']);
    const [box] = words.children;
    assert.equal(box.dataset.on, 'true');
    assert.equal(box.style.top, `${720 * 0.04}px`, 'off the words\' own edge, clear of the band and any spot row');
});

test('createLyricProgress_SizeScalesTheBar', () => {
    const screen = loadScreen();
    const small = progressOn(screen, 10);
    const large = progressOn(screen, 10);

    small.progress.set(duet);
    small.progress.place({ size: 'small' });
    large.progress.set(duet);
    large.progress.place({ size: 'large' });

    assert.ok(parseFloat(large.canvas.style.height) > parseFloat(small.canvas.style.height));
});

test('createLyricProgress_Cleared_HidesEverythingAndStopsDrawing', () => {
    const screen = loadScreen();
    const { progress, canvas, box, frames } = progressOn(screen, 10);

    progress.set(duet);
    assert.equal(frames.length, 1, 'a frame is queued while there is something to draw');

    progress.set(null);
    frames.shift()();

    assert.equal(canvas.hidden, true);
    assert.equal(box.dataset.on, 'false');
    assert.equal(frames.length, 0, 'no frame is queued once cleared');
});

test('createLyricProgress_NothingHoldingTheSong_HidesTheBars', () => {
    const screen = loadScreen();
    const { progress, canvas, setClock } = progressOn(screen, 10);

    progress.set(duet);
    setClock(null);
    progress.tick();

    assert.equal(canvas.hidden, true);
});

test('lyricProgressPhase_Outro_WaitsForTheLastPageToLeave', () => {
    const screen = loadScreen();
    const lingering = { ...outro, wordsUntilSeconds: 153 };

    assert.equal(screen.lyricProgressPhase(151, lingering), 'none', 'the last page is still up');
    assert.equal(screen.lyricProgressPhase(153.1, lingering), 'outro');
});

test('lyricProgressWordsUntil_IsWhenTheLastPageLeaves', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressWordsUntil({ pages: [{ showUntilSeconds: 40 }, { showUntilSeconds: 152.5 }, { showUntilSeconds: 90 }] }), 152.5);
    assert.equal(screen.lyricProgressWordsUntil({ pages: [] }), null);
    assert.equal(screen.lyricProgressWordsUntil(null), null);
});

test('createLyricProgress_Bars_TellTheStylesheetWhichEdgeAndSize', () => {
    const screen = loadScreen();
    const doc = fakeDoc();
    const layer = doc.createElement('div');
    const progress = screen.createLyricProgress(layer, () => 10, { doc, requestFrame: () => 1, now: () => 0, pixelRatio: () => 1 });

    progress.place({ edge: 'top', size: 'large' });
    progress.set(duet);
    assert.equal(layer.dataset.bars, 'top');

    progress.place({ edge: 'bottom', size: 'huge' });
    const [canvas] = layer.children;
    assert.deepEqual([layer.dataset.bars, canvas.style.height], ['bottom', `${720 * 0.042}px`], 'a size it does not know draws medium');

    progress.set({ ...duet, lanes: [] });
    assert.equal(layer.dataset.bars, undefined, 'bars that will not draw take no room');

    progress.set(outro);
    assert.equal(layer.dataset.bars, undefined, 'the outro box waits for the words instead');

    progress.set(duet);
    progress.set(null);
    assert.equal(layer.dataset.bars, undefined);
});

test('indexHtml_RowRoomForTheBars_MatchesTheBarsItDraws', () => {
    const fs = require('node:fs');
    const path = require('node:path');
    const ui = path.join(__dirname, '..', 'screen-ui');
    const html = fs.readFileSync(path.join(ui, 'index.html'), 'utf8');
    const screen = loadScreen();

    const heights = plain(screen.$('PROGRESS_BAR_HEIGHTS'));
    const cssVh = (pattern) => {
        const match = html.match(pattern);
        assert.ok(match, `index.html has no ${pattern}`);
        return Number(match[1]);
    };
    const asVh = (share) => Math.round(share * 1000) / 10;

    // Every size the bars draw has its room in the row, medium being the layer's own.
    assert.equal(cssVh(/\.kh-progress \{[^}]*--kh-progress-bar-h: ([\d.]+)vh/), asVh(heights.medium));
    for (const size of Object.keys(heights).filter((s) => s !== 'medium')) {
        const rule = new RegExp(`\\.kh-progress\\[data-size="${size}"\\] \\{ --kh-progress-bar-h: ([\\d.]+)vh`);
        assert.equal(cssVh(rule), asVh(heights[size]), size);
    }

    assert.equal(cssVh(/--kh-progress-gap: ([\d.]+)vh/), asVh(screen.$('PROGRESS_EDGE_GAP')));
    assert.equal(cssVh(/--kh-progress-marquee-gap: ([\d.]+)vh/), asVh(screen.$('PROGRESS_MARQUEE_GAP')));

    // The words stop this far short of a bar.
    assert.equal(cssVh(/--kh-words-bars-gap: ([\d.]+)vh/), 4.2);

    // The room is the bar, its gap on the edge side and its gap on the words' side: the bare edge's
    // and the words' own, or the marquee's tighter one where the marquee is the neighbour.
    assert.match(html, /\.kh-progress \{[^}]*--kh-progress-edge-gap: var\(--kh-progress-gap\);[^}]*--kh-progress-words-gap: var\(--kh-words-bars-gap\);/);
    assert.match(html, /\.kh-progress\[data-bars\] \{\s*height: calc\(max\(4px, var\(--kh-progress-bar-h\)\) \+ var\(--kh-progress-edge-gap\) \+ var\(--kh-progress-words-gap\)\);/);
    assert.match(html, /\.kh-progress\[data-beside-marquee="true"\] \{ --kh-progress-edge-gap: var\(--kh-progress-marquee-gap\); \}/);
    assert.match(html, /\.kh-progress\[data-marquee-inside="true"\] \{ --kh-progress-words-gap: var\(--kh-progress-marquee-gap\); \}/);
});

test('lyricProgressOutroFrom_IsWhenTheLastWordHasSettledAndTheLastPageHasGone', () => {
    const screen = loadScreen();

    assert.equal(screen.lyricProgressOutroFrom({ lastWordSeconds: 150, wordsUntilSeconds: 153 }), 153);
    assert.ok(Math.abs(screen.lyricProgressOutroFrom({ lastWordSeconds: 150, wordsUntilSeconds: 149 }) - 150.4) < 1e-9);
    assert.equal(screen.lyricProgressOutroFrom({ wordsUntilSeconds: 120 }), 120, 'the words alone will do');
    assert.equal(screen.lyricProgressOutroFrom({}), null);
});
