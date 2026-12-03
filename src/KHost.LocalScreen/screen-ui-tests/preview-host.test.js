'use strict';

// The venue editor's preview: the real page in an iframe, driven by the console's postMessage. The
// host here is the preview host (preview-host.js) over a real layout on a fake page.

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, plain } = require('./load-screen.js');
const { createFakeDom } = require('./fake-dom.js');

/// Made-up words: two pages, the first from 10 s, the last word ending at 30 s.
const lyrics = {
    bounds: { x: 0, y: 0, width: 640, height: 360 },
    pages: [
        {
            showFromSeconds: 10, showUntilSeconds: 20,
            lines: [{ syllables: [
                { text: 'We ', startSeconds: 11, endSeconds: 12 },
                { text: 'left ', startSeconds: 12, endSeconds: 13 },
                { text: 'the lights on', startSeconds: 13, endSeconds: 15 },
            ] }],
        },
        {
            showFromSeconds: 20, showUntilSeconds: 32,
            lines: [{ syllables: [{ text: 'and sang till dawn', startSeconds: 21, endSeconds: 30 }] }],
        },
    ],
};

const timedLyrics = {
    type: 'timed-lyrics',
    lyrics,
    intro: { title: 'Neon Harbour', artist: 'The Static Hours', singer: 'Jess' },
    progress: { mode: 'bars', lastWordSeconds: 30, durationSeconds: 60, lanes: [{ color: null, spans: [{ start: 11, end: 30 }] }] },
};

const ALL = ['between', 'singing'];
const item = (key, row, order, moments = ALL) => ({ key, row, order, size: 'medium', moments });

const classic = {
    type: 'screen-layout',
    items: [
        item('singer-name', 'top', 0),
        item('song-title', 'top', 1),
        item('guest-qr-code', 'top', 2, ['between']),
        item('lyric-progress', 'bottom', 0),
        item('marquee', 'bottom', 1),
    ],
    topGap: 2,
    bottomGap: 0,
    edgeMargins: { top: 0, bottom: 0, left: 0, right: 0 },
};

const contents = [
    { type: 'screen-component', key: 'singer-name', content: { $type: 'singerName', name: 'Jess' } },
    { type: 'screen-component', key: 'song-title', content: { title: 'Neon Harbour', artist: 'The Static Hours' } },
    { type: 'screen-component', key: 'guest-qr-code', content: { imageUrl: 'qr.svg', caption: 'Request a song' } },
    { type: 'screen-component', key: 'marquee', content: { entries: [{ kind: 'singer', text: 'Marco' }] } },
];

/// The preview host over a real layout, with a stand-in for player.js's handlers and a console
/// window that records what the preview posts.
function previewOn({ attach = true } = {}) {
    const screen = loadScreen({ include: ['preview-host.js'] });
    const dom = createFakeDom();
    const root = dom.withId('screen-layout');
    const words = dom.withId('words');
    const rows = {};
    for (const row of ['top', 'bottom']) {
        rows[row] = dom.element();
        rows[row].className = 'kh-row';
        rows[row].dataset.row = row;
        rows[row].rect = { left: 0, top: row === 'top' ? 0 : 800, width: 1600, height: 100 };
        rows[row].clientWidth = 1600;
    }
    root.rect = { left: 0, top: 0, width: 1600, height: 900 };
    words.rect = { left: 0, top: 100, width: 1600, height: 600 };

    const listeners = [];
    const win = { addEventListener: (type, fn) => { if (type === 'message') listeners.push(fn); } };
    const posted = [];
    const parent = { postMessage: (message, origin) => posted.push({ ...plain(message), origin }) };
    const frames = [];

    const host = screen.createPreviewHost({ win, doc: dom.doc, parent, requestFrame: (f) => frames.push(f) });
    const clock = () => { const held = host.heldClock(); return held === undefined ? null : held; };
    const layout = screen.createScreenLayout({ doc: dom.doc, root, rows, wordsLayer: dom.withId('lyric-outro'), clock, requestFrame: () => 0, ResizeObserverType: null });

    // player.js's handlers, as far as the preview reaches them.
    const received = [];
    let cleared = 0;
    host.bridge.receive((json) => {
        const message = JSON.parse(json);
        received.push(message);
        if (message.type === 'screen-layout') layout.setLayout(message);
        if (message.type === 'screen-component') layout.setContent(message.key, message.content);
        if (message.type === 'screen-state') layout.setState(message);
        if (message.type === 'timed-lyrics') {
            layout.setContent('lyric-progress', message.progress);
            layout.setWords({ firstPageAt: screen.introCardFirstPageAt(message.lyrics), outroFrom: screen.lyricProgressOutroFrom({ lastWordSeconds: message.progress.lastWordSeconds, wordsUntilSeconds: 32 }) });
        }
    });
    const parts = { layout, clearNextSinger: () => { cleared++; } };
    if (attach) host.attach(parts);

    const fromConsole = (data, source = parent) => listeners.forEach((fn) => fn({ source, data }));
    const pointer = (type, target, x, y) => dom.doc.dispatch(type, { target, clientX: x, clientY: y, button: 0, preventDefault() {} });
    const runFrames = () => { while (frames.length) frames.shift()(); };

    return { screen, dom, host, layout, rows, root, words, received, posted, fromConsole, pointer, runFrames, parts, cleared: () => cleared };
}

test('previewHost_Messages_ReachThePageInOrderAndOnlyFromTheConsole', () => {
    const { received, fromConsole } = previewOn();

    fromConsole({ khostPreview: 'messages', messages: [classic, ...contents] });
    fromConsole({ khostPreview: 'messages', messages: [{ type: 'next-singer', singer: 'Bo' }] }, { someone: 'else' });
    fromConsole({ khostPreview: 'something-else' });
    fromConsole('not an object');

    assert.deepEqual(received.map((m) => m.type), ['screen-layout', 'screen-component', 'screen-component', 'screen-component', 'screen-component']);
    assert.equal(received[1].content.name, 'Jess', 'content goes through as sent, a type tag and all');
});

test('previewHost_MessagesBeforeThePageIsReady_WaitForIt', () => {
    const page = previewOn({ attach: false });

    page.fromConsole({ khostPreview: 'messages', messages: [classic] });
    assert.deepEqual(page.received, []);

    page.host.attach(page.parts);
    assert.deepEqual(page.received.map((m) => m.type), ['screen-layout']);
});

test('previewHost_Bridge_SendsNothing', () => {
    const { host } = previewOn();
    assert.equal(host.bridge.send('{"type":"ready"}'), undefined, 'no host to hear it, and no error for that');
});

test('previewClockFor_LandsEachMomentInTheWords', () => {
    const screen = loadScreen({ include: ['preview-host.js'] });
    const at = (moment, progress = timedLyrics.progress) => screen.previewClockFor(moment, lyrics, progress);

    assert.equal(at('singing'), 12.5, 'inside the first page, on a word');
    assert.equal(at('between'), null);
    assert.equal(at('break'), null, 'no longer a moment of its own');
    assert.equal(at('intro'), null, 'no longer a moment of its own');
    assert.equal(screen.previewClockFor('singing', null), 0, 'no words: the song\'s top');
});

test('previewHost_Moment_HoldsTheClockAndTellsThePageWhatTheHostWould', () => {
    const { host, layout, received, fromConsole, cleared } = previewOn();
    fromConsole({ khostPreview: 'messages', messages: [classic, ...contents, timedLyrics, { type: 'next-singer', singer: 'Bo', background: 'over' }] });
    assert.equal(host.heldClock(), undefined, 'no moment picked: the page\'s own clock runs');

    const states = () => received.filter((m) => m.type === 'screen-state').map((m) => m.performanceUnderWay);

    fromConsole({ khostPreview: 'moment', moment: 'singing' });
    assert.equal(host.heldClock(), 12.5);
    assert.equal(layout.tick(), 'singing');
    assert.equal(cleared(), 1, 'the next-singer card comes down for a song');

    const before = received.filter((m) => m.type === 'next-singer').length;
    fromConsole({ khostPreview: 'moment', moment: 'between' });
    assert.equal(host.heldClock(), null, 'no song');
    assert.equal(layout.tick(), 'between');
    assert.equal(received.filter((m) => m.type === 'next-singer').length, before + 1, 'the card the console sent goes up again');

    assert.deepEqual(states(), [true, false]);

    fromConsole({ khostPreview: 'moment', moment: 'break' });
    assert.equal(host.moment, 'between', 'break music is part of between singers now');

    fromConsole({ khostPreview: 'moment', moment: 'outro' });
    assert.equal(host.moment, 'between', 'the old song parts are no moments now');

    fromConsole({ khostPreview: 'moment', moment: 'sometime' });
    assert.equal(host.moment, 'between', 'a moment it does not know changes nothing');
});

test('previewHost_MessagesUnderAMoment_KeepTheMoment', () => {
    const { layout, fromConsole, received } = previewOn();
    fromConsole({ khostPreview: 'moment', moment: 'between' });
    fromConsole({ khostPreview: 'messages', messages: [classic, { type: 'screen-state', performanceUnderWay: true }] });

    assert.equal(layout.tick(), 'between', 'the console\'s moment wins over a state in the batch');
    assert.deepEqual(plain(received.at(-1)), { type: 'screen-state', performanceUnderWay: false });
});

/// Classic, singing, with every component given a box: singer and song at the left, the gap, the
/// code at the right; the bar and marquee across the bottom.
function classicOnScreen() {
    const page = previewOn();
    page.fromConsole({ khostPreview: 'messages', messages: [classic, ...contents, timedLyrics] });
    page.fromConsole({ khostPreview: 'moment', moment: 'singing' });
    page.layout.tick();

    const el = (key) => page.layout.element(key);
    el('singer-name').rect = { left: 10, top: 10, width: 100, height: 60 };
    el('song-title').rect = { left: 120, top: 10, width: 100, height: 60 };
    page.layout.rows().top.gapElement.rect = { left: 230, top: 0, width: 1200, height: 80 };
    el('guest-qr-code').rect = { left: 1440, top: 10, width: 150, height: 150 };
    el('lyric-progress').rect = { left: 0, top: 800, width: 1600, height: 50 };
    el('marquee').rect = { left: 0, top: 850, width: 1600, height: 50 };
    return { ...page, el };
}

/// The "Up next" card's preview swaps what sits behind everything, to judge the card's contrast.
test('previewHost_Backdrop_SetsTheStageAndFallsBackToDark', () => {
    const { dom, fromConsole } = classicOnScreen();
    fromConsole({ khostPreview: 'backdrop', backdrop: 'white' });
    assert.equal(dom.doc.documentElement.dataset.khBackdrop, 'white');
    fromConsole({ khostPreview: 'backdrop', backdrop: 'sparkles' });
    assert.equal(dom.doc.documentElement.dataset.khBackdrop, 'dark');
});

test('previewHost_NotEditable_IgnoresThePointer', () => {
    const { el, pointer, posted } = classicOnScreen();

    pointer('pointerdown', el('singer-name'), 60, 40);
    pointer('pointerup', el('singer-name'), 60, 40);

    assert.deepEqual(posted.filter((m) => m.khostPreview !== 'metrics'), []);
});

test('previewHost_Click_PicksTheComponent', () => {
    const { el, pointer, posted, fromConsole, dom } = classicOnScreen();
    fromConsole({ khostPreview: 'editable', on: true });
    assert.equal(dom.doc.documentElement.dataset.khEditable, 'true');

    pointer('pointerdown', el('marquee'), 400, 870);
    pointer('pointerup', el('marquee'), 402, 871);

    assert.deepEqual(posted.filter((m) => m.khostPreview !== 'metrics'), [{ khostPreview: 'picked', key: 'marquee', origin: '*' }]);
});

test('previewHost_DragAlongARow_PostsWhereItLandsAndLeavesTheLayoutAlone', () => {
    const { el, pointer, posted, fromConsole, dom, layout } = classicOnScreen();
    fromConsole({ khostPreview: 'editable', on: true });

    pointer('pointerdown', el('singer-name'), 60, 40);
    pointer('pointermove', el('singer-name'), 700, 40);
    assert.equal(dom.doc.documentElement.dataset.khDragging, 'true', 'both rows show as drop targets');
    pointer('pointerup', el('singer-name'), 1435, 40);

    assert.deepEqual(posted.filter((m) => m.khostPreview !== 'metrics'),
        [{ khostPreview: 'moved', key: 'singer-name', row: 'top', index: 1, gapIndex: 1, origin: '*' }],
        'past the gap, before the code: the song alone stays left');
    assert.equal(dom.doc.documentElement.dataset.khDragging, 'false');
    assert.deepEqual(plain(layout.rows().top.keys), ['singer-name', 'song-title', 'guest-qr-code'], 'the console moves it, not the page');
});

test('previewHost_DragToTheOtherRow_PostsTheRowAndPlace', () => {
    const { el, pointer, posted, fromConsole } = classicOnScreen();
    fromConsole({ khostPreview: 'editable', on: true });

    pointer('pointerdown', el('guest-qr-code'), 1500, 60);
    pointer('pointermove', el('guest-qr-code'), 900, 500);
    pointer('pointerup', el('guest-qr-code'), 1590, 880);

    assert.deepEqual(posted.filter((m) => m.khostPreview !== 'metrics'),
        [{ khostPreview: 'moved', key: 'guest-qr-code', row: 'bottom', index: 2, gapIndex: 0, origin: '*' }],
        'after the band column, at the right');
});

/// The split between a row's sides is no handle: pressing on it and dragging moves nothing.
test('previewHost_TheSplit_IsNotDraggable', () => {
    const { pointer, posted, fromConsole, layout } = classicOnScreen();
    fromConsole({ khostPreview: 'editable', on: true });
    const gap = layout.rows().top.gapElement;

    pointer('pointerdown', gap, 800, 40);
    pointer('pointermove', gap, 300, 40);
    pointer('pointerup', gap, 100, 40);

    assert.deepEqual(posted.filter((m) => m.khostPreview !== 'metrics'), []);
});

test('previewHost_EveryPass_PostsTheWordsShareAndWhetherARowIsTooFull', () => {
    const { posted, fromConsole, runFrames, rows } = previewOn();
    runFrames();
    posted.length = 0;

    rows.top.scrollWidth = 2000;
    fromConsole({ khostPreview: 'messages', messages: [classic, ...contents] });
    runFrames();

    const metrics = posted.filter((m) => m.khostPreview === 'metrics');
    assert.equal(metrics.length, 1, 'one report a frame, however many passes it held');
    assert.deepEqual(metrics[0], { khostPreview: 'metrics', wordsHeight: 600 / 900, topOverflow: true, bottomOverflow: false, origin: '*' });
});
