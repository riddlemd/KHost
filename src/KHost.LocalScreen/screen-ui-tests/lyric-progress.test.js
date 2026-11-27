'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, plain } = require('./load-screen.js');

/// Just enough of a DOM for the progress: elements that hold children, styles and data, and a 2D
/// context that records the fills it was asked for.
function fakeDoc() {
    function element(tag) {
        const style = {
            setProperty(name, value) { this[name] = value; },
            removeProperty(name) { delete this[name]; },
        };
        return {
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
                        return () => {};
                    },
                    set(target, key, value) { target[key] = value; return true; },
                });
            },
        };
    }
    return { createElement: element };
}

function progressOn(screen, clockAt, { marqueeInset } = {}) {
    const doc = fakeDoc();
    const layer = doc.createElement('div');
    const frames = [];
    let t = clockAt;
    const progress = screen.createLyricProgress(layer, () => t, {
        doc,
        marqueeInset,
        requestFrame: (f) => { frames.push(f); return frames.length; },
        now: () => 0,
        pixelRatio: () => 1,
    });
    const [canvas, box] = layer.children;
    return { progress, canvas, box, frames, setClock(at) { t = at; } };
}

const duet = {
    mode: 'bars',
    position: 'bottom',
    size: 'medium',
    lastWordSeconds: 150,
    durationSeconds: 200,
    lanes: [
        { color: '#0080ff', spans: [{ start: 10, end: 20 }, { start: 140, end: 150 }] },
        { color: null, spans: [{ start: 60, end: 70 }] },
    ],
};

const outro = { mode: 'outro', position: 'bottom', size: 'medium', lastWordSeconds: 150, durationSeconds: 165, lanes: [] };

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
    const { progress, canvas, box } = progressOn(screen, 65);

    progress.set(duet);

    assert.equal(canvas.hidden, false);
    assert.equal(box.dataset.on, 'false');
    assert.ok(canvas.fills.includes('#0080ff'), 'the first singer in their colour');
    assert.ok(canvas.fills.includes('#8558fa'), "a singer with no colour takes the screen's own");
});

test('createLyricProgress_Bars_ALaneWithNoColourTakesTheVenuesSungColour', () => {
    const screen = loadScreen();
    const { progress, canvas } = progressOn(screen, 65);

    progress.setColours({ sung: '#ff00aa' });
    progress.set(duet);

    assert.ok(canvas.fills.includes('#ff00aa'));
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

test('createLyricProgress_OnTheMarqueesEdge_SitsInPastTheBand', () => {
    const screen = loadScreen();
    const { progress, canvas } = progressOn(screen, 10, { marqueeInset: (edge) => (edge === 'bottom' ? 60 : 0) });

    progress.set(duet);

    // 720 high: the band, then a 1.4% gap from it (half the bare edge's).
    assert.equal(canvas.style.bottom, `${720 * 0.014 + 60}px`);
    assert.equal(canvas.style.top, '');
});

test('createLyricProgress_AtTheTop_SitsAgainstTheTopEdge', () => {
    const screen = loadScreen();
    const { progress, canvas } = progressOn(screen, 10, { marqueeInset: (edge) => (edge === 'bottom' ? 60 : 0) });

    progress.set({ ...duet, position: 'top' });

    assert.equal(canvas.style.top, `${720 * 0.028}px`, 'a marquee on the other edge is not in the way');
    assert.equal(canvas.style.bottom, '');
});

test('createLyricProgress_SizeScalesTheBar', () => {
    const screen = loadScreen();
    const small = progressOn(screen, 10);
    const large = progressOn(screen, 10);

    small.progress.set({ ...duet, size: 'small' });
    large.progress.set({ ...duet, size: 'large' });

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

    progress.set({ ...duet, position: 'top', size: 'large' });
    assert.deepEqual([layer.dataset.bars, layer.dataset.size], ['top', 'large']);

    progress.set({ ...duet, size: 'huge' });
    assert.deepEqual([layer.dataset.bars, layer.dataset.size], ['bottom', 'medium'], 'a size it does not know draws medium');

    progress.set({ ...duet, lanes: [] });
    assert.equal(layer.dataset.bars, undefined, 'bars that will not draw take no room');

    progress.set(outro);
    assert.equal(layer.dataset.bars, undefined, 'the outro box waits for the words instead');

    progress.set({ ...duet, size: 'small' });
    progress.set(null);
    assert.deepEqual([layer.dataset.bars, layer.dataset.size], [undefined, undefined]);
});

test('indexHtml_WordsClearance_MatchesTheBarsItDraws', () => {
    const fs = require('node:fs');
    const path = require('node:path');
    const ui = path.join(__dirname, '..', 'screen-ui');
    const html = fs.readFileSync(path.join(ui, 'index.html'), 'utf8');
    const js = fs.readFileSync(path.join(ui, 'lyric-progress.js'), 'utf8');

    const heights = JSON.parse(js.match(/PROGRESS_BAR_HEIGHTS = (\{[^}]*\})/)[1].replace(/(\w+):/g, '"$1":'));
    const gap = Number(js.match(/PROGRESS_EDGE_GAP = ([\d.]+)/)[1]);
    const marqueeGap = Number(js.match(/PROGRESS_MARQUEE_GAP = ([\d.]+)/)[1]);
    const cssVh = (pattern) => Number(html.match(pattern)[1]);
    const asVh = (share) => Math.round(share * 1000) / 10;

    assert.equal(cssVh(/:root \{[^}]*--kh-progress-bar-h: ([\d.]+)vh/), asVh(heights.medium));
    assert.equal(cssVh(/data-size="small"\]\) \{ --kh-progress-bar-h: ([\d.]+)vh/), asVh(heights.small));
    assert.equal(cssVh(/data-size="large"\]\) \{ --kh-progress-bar-h: ([\d.]+)vh/), asVh(heights.large));
    assert.equal(cssVh(/--kh-progress-gap: ([\d.]+)vh/), asVh(gap));
    assert.equal(cssVh(/--kh-progress-marquee-gap: ([\d.]+)vh/), asVh(marqueeGap));
});
