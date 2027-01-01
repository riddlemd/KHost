'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, plain } = require('./load-screen.js');
const { createFakeDom } = require('./fake-dom.js');
const fs = require('node:fs');
const path = require('node:path');

/// A layout over a fake page: the two rows, the words' layer, and a settable clock.
function layoutOn(screen) {
    const dom = createFakeDom();
    const root = dom.withId('screen-layout');
    const rows = {};
    for (const row of ['top', 'bottom']) {
        rows[row] = dom.element();
        rows[row].className = 'kh-row';
        rows[row].dataset.row = row;
    }
    const wordsLayer = dom.withId('lyric-outro');
    let t = null;
    const layout = screen.createScreenLayout({
        doc: dom.doc,
        root,
        rows,
        wordsLayer,
        clock: () => t,
        requestFrame: () => 0,
        ResizeObserverType: null,
    });
    return { ...dom, root, rows, wordsLayer, layout, setClock(at) { t = at; } };
}

const ALL = ['between', 'singing'];
const SONG = ['singing'];
const item = (key, row, order, { size = 'medium', moments = ALL } = {}) => ({ key, row, order, size, moments });

/// A row as the room sees it: each component by key, a stack of bands as [a + b], the gap as ↔ (or
/// nothing while idle), and a reserved component in brackets.
function shape(row) {
    return row.children.map((child) => {
        if (child.className === 'kh-gap') return child.dataset.idle === 'true' ? null : '↔';
        if (child.className === 'kh-bandstack') return `[${child.children.map(shapeOf).join(' + ')}]`;
        return shapeOf(child);
    }).filter(Boolean);
}

function shapeOf(el) {
    return el.dataset.layoutState === 'reserved' ? `(${el.dataset.component})` : el.dataset.component;
}

const bars = { mode: 'bars', lastWordSeconds: 150, durationSeconds: 200, lanes: [{ color: '#0080ff', spans: [{ start: 10, end: 20 }] }] };

/// The mockup's Classic layout: singer and song top-left, the guest code top-right; the lyric bar
/// and the marquee stacked along the bottom.
const classic = {
    items: [
        item('singer-name', 'top', 0),
        item('song-title', 'top', 1),
        item('guest-qr-code', 'top', 2, { size: 'small', moments: ['between'] }),
        item('lyric-progress', 'bottom', 0),
        item('marquee', 'bottom', 1),
    ],
    topGap: 2,
    bottomGap: 0,
};

function fillClassic(layout) {
    layout.setContent('singer-name', { name: 'Jess' });
    layout.setContent('song-title', { title: 'Neon Harbor', artist: 'The Static Hours' });
    layout.setContent('guest-qr-code', { imageUrl: 'qr.svg', caption: 'Request a song' });
    layout.setContent('lyric-progress', bars);
    layout.setContent('marquee', { entries: [{ kind: 'singer', text: 'Marco' }] });
}

test('screenLayoutNormalize_KeepsOnlyWhatEachComponentMayTake', () => {
    const screen = loadScreen();

    const layout = plain(screen.screenLayoutNormalize({
        items: [
            item('marquee', 'middle', 0),
            item('lyric-progress', 'top', 3, { size: 'huge', moments: ['singing', 'sometimes', 'between'] }),
            item('up-next', 'bottom', 1, { size: 'extra-large', moments: ['between'] }),
            item('up-next', 'top', 0),
            item('mystery', 'top', 0),
        ],
        topGap: 2.7,
        bottomGap: -1,
        edgeMargins: { top: 0, bottom: 5.1, left: 'wide', right: -2 },
    }));

    assert.deepEqual(layout.items.map((e) => e.key),
        ['marquee', 'lyric-progress', 'guest-qr-code', 'song-title', 'singer-name', 'up-next', 'break-music-card', 'venue-logo', 'host-logo'],
        'every component the page knows, in the host\'s order; an unknown one is left out');
    assert.equal(layout.items[0].row, 'off', 'a row it does not know is off');
    assert.deepEqual([layout.items[1].row, layout.items[1].order, layout.items[1].size, layout.items[1].moments], ['top', 3, 'medium', ['singing']],
        'a size it does not know is medium; moments only those the bar has anything to show at');
    assert.equal(layout.items[2].row, 'off', 'a component not listed is off');
    assert.deepEqual([layout.items[5].row, layout.items[5].size, layout.items[5].moments], ['bottom', 'extra-large', ['between']], 'the first entry wins');
    assert.deepEqual([layout.gaps, layout.edgeMargins], [{ top: 2, bottom: 0 }, { top: 0, bottom: 5.1, left: 0, right: 0 }],
        'each edge its own; one that is not a positive number is the screen\'s own');
    assert.deepEqual(plain(screen.screenLayoutNormalize({ items: [] })).edgeMargins, { top: 0, bottom: 0, left: 0, right: 0 },
        'none sent, every edge the screen\'s own');
});

test('screenLayoutMoment_ReadsTheNightFromTheSongAndTheHost', () => {
    const screen = loadScreen();
    const words = { firstPageAt: 12, outroFrom: 150 };
    const singing = { performanceUnderWay: true };
    const at = (t, state = singing, w = words) => screen.screenLayoutMoment({ state, words: w, t });

    // The whole song is singing, intro and outro alike.
    assert.equal(at(5), 'singing');
    assert.equal(at(-2), 'singing', 'a lead-in hold runs the clock below zero');
    assert.equal(at(null), 'singing', 'loaded and not yet playing');
    assert.equal(at(12), 'singing');
    assert.equal(at(151), 'singing');
    assert.equal(at(5, singing, null), 'singing', 'no timed words');
    assert.equal(at(5, null), 'singing', 'words held by the clock are a song even without the host saying so');
    assert.equal(at(null, null), 'between', 'words left loaded with nothing holding them are not');
    assert.equal(at(5, null, null), 'between', 'an ad plays with no words and no performance');
    assert.equal(at(null, {}, null), 'between');
});

/// Which part of a song is under way: the screen's own business (a component sitting one out), not
/// a moment a host ticks.
test('screenLayoutSongPart_ReadsThePartFromTheWords', () => {
    const screen = loadScreen();
    const words = { firstPageAt: 12, outroFrom: 150 };
    const singing = { performanceUnderWay: true };
    const at = (t, state = singing, w = words) => screen.screenLayoutSongPart({ state, words: w, t });

    assert.equal(at(5), 'intro');
    assert.equal(at(null), 'intro', 'loaded and not yet playing');
    assert.equal(at(12), 'words');
    assert.equal(at(150), 'words');
    assert.equal(at(151), 'outro');
    assert.equal(at(5, singing, null), 'words', 'no timed words, no intro');
    assert.equal(at(null, {}, null), null, 'no song');
});

test('screenLayoutState_DuringASong_KeepsTheRoomOfAComponentShownAtAnotherSongMoment', () => {
    const screen = loadScreen();
    const entry = (moments, row = 'top') => ({ row, moments });

    assert.equal(screen.screenLayoutState(entry(['singing']), 'singing'), 'on');
    assert.equal(screen.screenLayoutState(entry(['singing']), 'singing', { hiddenIn: ['intro'], part: 'intro' }), 'reserved', 'sits the intro out, its room kept');
    assert.equal(screen.screenLayoutState(entry(['singing']), 'singing', { hiddenIn: ['intro'], part: 'words' }), 'on');
    assert.equal(screen.screenLayoutState(entry(['singing']), 'between'), 'off', 'between songs the words are refitted anyway');
    assert.equal(screen.screenLayoutState(entry(['between']), 'singing'), 'off', 'never in this song, so no room');
    assert.equal(screen.screenLayoutState(entry(ALL, 'off'), 'singing'), 'off');
    assert.equal(screen.screenLayoutState(entry(ALL), 'singing', { has: false }), 'off', 'nothing to show and nothing to hold it with');
    assert.equal(screen.screenLayoutState(entry(ALL), 'singing', { has: false, canHold: true }), 'reserved', 'its placeholder holds its room');
    assert.equal(screen.screenLayoutState(entry(ALL), 'between', { has: false, canHold: true }), 'off');
});

test('createScreenLayout_Classic_PutsEachRowInOrderWithTheBandsStackedAndTheGapBetween', () => {
    const screen = loadScreen();
    const { layout, rows, setClock } = layoutOn(screen);

    fillClassic(layout);
    layout.setState({ performanceUnderWay: true });
    layout.setWords({ firstPageAt: 10, outroFrom: 150 });
    layout.setLayout(classic);
    setClock(40);
    assert.equal(layout.tick(), 'singing');

    assert.deepEqual(shape(rows.top), ['singer-name', 'song-title', '↔'],
        'the code is not ticked for Singing (the whole song), so it gives its room back');
    assert.deepEqual(shape(rows.bottom), ['[lyric-progress + marquee]'], 'a band takes the gap\'s space; first in the row on top');

    const [singer] = rows.top.children;
    assert.deepEqual([singer.dataset.row, singer.dataset.kind], ['top', 'badge']);

    // Between singers it is up, at the top right, small.
    layout.setState({ performanceUnderWay: false });
    layout.setWords(null);
    setClock(null);
    assert.equal(layout.tick(), 'between');
    const code = rows.top.children.find((c) => c.dataset && c.dataset.component === 'guest-qr-code');
    assert.deepEqual([code.dataset.size, code.dataset.kind], ['small', 'badge']);
});

test('createScreenLayout_BandsInOneRow_TellTheBarWhichSideTheMarqueeIsOn', () => {
    const screen = loadScreen();
    const { layout, rows } = layoutOn(screen);
    const bar = layout.element('lyric-progress');
    layout.setContent('lyric-progress', bars);
    layout.setContent('marquee', { message: 'Two-for-one wings' });

    // Bottom row, bar first: the stack runs bar then marquee, and the marquee sits on the edge.
    layout.setLayout({ items: [item('lyric-progress', 'bottom', 0), item('marquee', 'bottom', 1)] });
    layout.setState({ performanceUnderWay: true });
    assert.deepEqual(shape(rows.bottom), ['[lyric-progress + marquee]']);
    assert.deepEqual([bar.dataset.bars, bar.dataset.besideMarquee, bar.dataset.marqueeInside], ['bottom', 'true', undefined]);

    // Top row, bar first: the bar is on the edge, the marquee between it and the words.
    layout.setLayout({ items: [item('lyric-progress', 'top', 0), item('marquee', 'top', 1)] });
    assert.deepEqual(shape(rows.top), ['[lyric-progress + marquee]']);
    assert.deepEqual([bar.dataset.bars, bar.dataset.besideMarquee, bar.dataset.marqueeInside], ['top', undefined, 'true']);
    assert.equal(layout.element('marquee').dataset.row, 'top', 'the marquee\'s hairline faces the words');

    // Alone, the bar keeps the bare edge's gap and the words' wider one.
    layout.setLayout({ items: [item('lyric-progress', 'top', 0)] });
    assert.deepEqual([bar.dataset.besideMarquee, bar.dataset.marqueeInside], [undefined, undefined]);
});

test('createScreenLayout_BandsApartInTheOrder_StillStackAtTheFirstBandsPlace', () => {
    const screen = loadScreen();
    const { layout, rows } = layoutOn(screen);
    layout.setContent('singer-name', { name: 'Jess' });
    layout.setContent('guest-qr-code', { imageUrl: 'qr.svg' });
    layout.setContent('lyric-progress', bars);
    layout.setContent('marquee', { message: 'Hi' });
    layout.setState({ performanceUnderWay: true });

    layout.setLayout({
        items: [
            item('singer-name', 'bottom', 0),
            item('marquee', 'bottom', 1),
            item('guest-qr-code', 'bottom', 2),
            item('lyric-progress', 'bottom', 3),
        ],
        bottomGap: 4,
    });

    assert.deepEqual(shape(rows.bottom), ['singer-name', '[marquee + lyric-progress]', 'guest-qr-code'],
        'badges beside the column shorten every band in it; the gap does nothing beside a band');
});

test('createScreenLayout_Gap_SplitsTheRowWhenNoBandIsShown', () => {
    const screen = loadScreen();
    const { layout, rows, setClock } = layoutOn(screen);
    layout.setContent('lyric-progress', bars);
    layout.setContent('guest-qr-code', { imageUrl: 'qr.svg' });
    layout.setContent('break-music-card', { title: 'Slow Signal' });
    layout.setLayout({
        items: [
            item('break-music-card', 'bottom', 0, { moments: ['between'] }),
            item('lyric-progress', 'bottom', 1, { moments: SONG }),
            item('guest-qr-code', 'bottom', 2),
        ],
        bottomGap: 1,
    });

    layout.setState({ performanceUnderWay: false });
    assert.equal(layout.moment, 'between');
    assert.deepEqual(shape(rows.bottom), ['break-music-card', '↔', 'guest-qr-code'], 'the card left, the code right');

    layout.setState({ performanceUnderWay: true });
    layout.setWords({ firstPageAt: 10, outroFrom: 150 });
    setClock(40);
    layout.tick();
    assert.deepEqual(shape(rows.bottom), ['[lyric-progress]', 'guest-qr-code'], 'the bar fills the space instead');

    // The music stopped: the host takes the card's content away, as it does whenever none plays.
    layout.setState({});
    layout.setContent('break-music-card', null);
    setClock(null);
    layout.setWords(null);
    assert.deepEqual(shape(rows.bottom), ['↔', 'guest-qr-code'], 'between singers with no music: only the code, still on the right');
});

test('createScreenLayout_Order_IsTheLayoutsNotTheMessages', () => {
    const screen = loadScreen();
    const { layout, rows } = layoutOn(screen);
    layout.setContent('singer-name', { name: 'Jess' });
    layout.setContent('song-title', { title: 'Neon Harbor' });
    layout.setContent('venue-logo', { imageUrl: 'logo.png' });
    layout.setState({ performanceUnderWay: true });

    layout.setLayout({ items: [item('venue-logo', 'top', 2), item('singer-name', 'top', 0), item('song-title', 'top', 1)], topGap: 3 });

    assert.deepEqual(shape(rows.top), ['singer-name', 'song-title', 'venue-logo', '↔'], 'all three at the left');
    assert.deepEqual(plain(layout.rows().top.keys), ['singer-name', 'song-title', 'venue-logo']);
    assert.equal(layout.rows().top.gap, 3);
});

test('createScreenLayout_Moments_ShowOnlyThenAndHoldTheRoomThroughTheSong', () => {
    const screen = loadScreen();
    const { layout, rows, setClock } = layoutOn(screen);

    layout.setLayout({ items: [item('singer-name', 'top', 0, { moments: ['singing'] }), item('up-next', 'bottom', 0, { moments: ['between'] })] });
    layout.setContent('singer-name', { name: 'Ana' });
    layout.setContent('up-next', { singer: 'Bo', song: 'Jolene' });
    layout.setState({ performanceUnderWay: true });
    layout.setWords({ firstPageAt: 10, outroFrom: 100 });

    // Singing is the whole song: shown from the intro to the last note, at the right (none before the gap).
    setClock(2);
    assert.equal(layout.tick(), 'singing');
    assert.deepEqual(shape(rows.top), ['↔', 'singer-name']);
    assert.deepEqual(shape(rows.bottom), [], 'not this song\'s, so no room at all');

    setClock(120);
    assert.equal(layout.tick(), 'singing');
    assert.deepEqual(shape(rows.top), ['↔', 'singer-name']);

    setClock(null);
    layout.setWords(null);
    layout.setState({ performanceUnderWay: false });
    assert.equal(layout.moment, 'between');
    assert.deepEqual(shape(rows.bottom), ['↔', 'up-next']);
    assert.deepEqual(shape(rows.top), [], 'between songs a song-only component gives its room back');
});

/// Song & artist sits the intro out while the intro card names the song, keeping its room, so the
/// words do not resize when the card goes.
test('createScreenLayout_SongTitle_SitsTheIntroOutKeepingItsRoom', () => {
    const screen = loadScreen();
    const { layout, rows, setClock } = layoutOn(screen);

    layout.setLayout({ items: [item('song-title', 'top', 0, { moments: ['singing'] })] });
    layout.setContent('song-title', { title: 'Jolene', artist: 'Dolly Parton' });
    layout.setState({ performanceUnderWay: true });
    layout.setWords({ firstPageAt: 10, outroFrom: 100 });

    setClock(2);
    layout.tick();
    assert.deepEqual(shape(rows.top), ['↔', '(song-title)'], 'its room held, out of sight');

    setClock(20);
    layout.tick();
    assert.deepEqual(shape(rows.top), ['↔', 'song-title']);

    setClock(120);
    layout.tick();
    assert.deepEqual(shape(rows.top), ['↔', 'song-title'], 'and through the outro');
});

test('createScreenLayout_ContentGoneMidSong_KeepsItsRoomUntilTheSongEnds', () => {
    const screen = loadScreen();
    const { layout, rows, setClock } = layoutOn(screen);
    const upNext = layout.element('up-next');

    layout.setLayout({ items: [item('up-next', 'top', 0, { moments: ['between', 'singing'] })] });
    layout.setState({ performanceUnderWay: true });
    layout.setWords({ firstPageAt: 10, outroFrom: 100 });
    setClock(20);
    layout.tick();
    assert.deepEqual(shape(rows.top), ['↔', '(up-next)'], 'nobody queued from the start: held by its placeholder');

    layout.setContent('up-next', { singer: 'Bo', song: 'Jolene' });
    assert.deepEqual(shape(rows.top), ['↔', 'up-next']);
    assert.equal(upNext.children[1].textContent, 'Bo');

    layout.setContent('up-next', null);
    assert.deepEqual(shape(rows.top), ['↔', '(up-next)'], 'the queue ran dry mid-song; the words keep their size');

    layout.setState({});
    setClock(null);
    layout.setWords(null);
    assert.deepEqual(shape(rows.top), [], 'between songs nothing to show is no room');
});

test('createScreenLayout_NothingToShow_TakesNoRoom', () => {
    const screen = loadScreen();
    const { layout, rows } = layoutOn(screen);

    layout.setLayout({ items: [item('venue-logo', 'top', 0), item('marquee', 'bottom', 0), item('guest-qr-code', 'bottom', 1)] });
    layout.setContent('marquee', { entries: [], message: '' });
    layout.setContent('venue-logo', { imageUrl: 'logo.png' });
    assert.deepEqual(shape(rows.bottom), [], 'a marquee with nothing to say is no band');
    assert.deepEqual(shape(rows.top), ['↔', 'venue-logo'], 'no gap count: everything at the right');

    // A logo that will not load is nothing to show: it hides and asks for another pass.
    layout.element('venue-logo').dispatch('error');
    assert.deepEqual(shape(rows.top), []);
});

/// A draft on an idle screen: everything placed shows, whatever the moment; what has nothing to say
/// stands in as its named outline, at its size; what has something shows itself.
test('createScreenLayout_Draft_ShowsEverythingPlaced_WithAStandInForWhatHasNothingToShow', () => {
    const screen = loadScreen();
    const { layout, rows } = layoutOn(screen);
    const named = (entry) => ({ ...entry, name: { 'singer-name': "Singer's name", 'guest-qr-code': 'Guest QR code', marquee: 'Marquee' }[entry.key] });

    layout.setContent('marquee', { entries: [{ kind: 'singer', text: 'Marco' }] });
    layout.setLayout({
        items: [
            named(item('singer-name', 'top', 0, { moments: SONG })),
            named(item('guest-qr-code', 'top', 1, { size: 'large' })),
            named(item('marquee', 'bottom', 0)),
        ],
        topGap: 1,
        draft: true,
    });

    const standIn = (row, key) => row.children.find((c) => c.className === 'kh-draft-stand-in' && c.dataset.component === key);
    assert.equal(standIn(rows.top, 'singer-name').textContent, "Singer's name", 'shown between singers in a draft, though it is a song\'s');
    assert.equal(standIn(rows.top, 'guest-qr-code').dataset.size, 'large');
    assert.equal(shape(rows.top).join(' '), 'singer-name ↔ guest-qr-code');
    assert.equal(shape(rows.bottom).join(' '), '[marquee]', 'the marquee has names, so it shows itself');
    const stack = rows.bottom.children.find((c) => c.className === 'kh-bandstack');
    assert.equal(stack.children[0].className.includes('kh-draft-stand-in'), false);

    // Saved or canceled: the screen goes back to what it shows for real.
    layout.setLayout({ items: [item('singer-name', 'top', 0, { moments: SONG }), item('guest-qr-code', 'top', 1), item('marquee', 'bottom', 0)], topGap: 1 });
    assert.deepEqual(shape(rows.top), []);
    assert.equal(shape(rows.bottom).join(' '), '[marquee]');
});

test('createScreenLayout_SameLayoutAgain_MovesNothing', () => {
    const screen = loadScreen();
    const { layout, moves } = layoutOn(screen);

    fillClassic(layout);
    layout.setLayout(classic);
    const before = moves.count;

    layout.setLayout(classic);
    layout.setState({});
    layout.tick();

    assert.equal(moves.count, before, 'a draft resent on every edit costs nothing when nothing moved');
});

test('createScreenLayout_Layout_SetsEachEdgesMarginAndEachComponentsSize', () => {
    const screen = loadScreen();
    const { layout, doc } = layoutOn(screen);
    const style = doc.documentElement.style;
    const margins = () => ['top', 'bottom', 'left', 'right'].map((edge) => style.getPropertyValue(`--kh-edge-${edge}`));

    layout.setLayout({ items: [item('guest-qr-code', 'bottom', 0, { size: 'extra-large' }), item('marquee', 'top', 0, { size: 'large' })],
        edgeMargins: { top: 0.5, bottom: 5.1, left: 1, right: 2.5 } });

    assert.deepEqual(margins(), ['0.5vmin', '5.1vmin', '1vmin', '2.5vmin'], 'each edge its own, so a TV that crops one more is met there');
    assert.equal(layout.element('guest-qr-code').dataset.size, 'extra-large');
    assert.equal(layout.element('marquee').dataset.size, undefined, 'the marquee sizes by its own text size');

    layout.setLayout({ items: [], edgeMargins: { top: 0, bottom: 3, left: 0, right: 0 } });
    assert.deepEqual(margins(), ['', '3vmin', '', ''], 'zero is the screen\'s own margin');
});

test('screenPage_EdgeMargins_PadTheRowsSoBandsMoveWithTheirBadges', () => {
    // The rows carry the margins, not the badges: a marquee or lyric bar moves in with the components
    // beside it, so a TV that crops an edge crops neither, and their tops stay level.
    const html = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'index.html'), 'utf8');
    const rule = (selector) => {
        const at = html.indexOf(`${selector} {`);
        assert.ok(at >= 0, `${selector} has a rule`);
        return html.slice(at, html.indexOf('}', at));
    };

    assert.match(rule('.kh-row[data-row="top"]'), /padding:\s*var\(--kh-edge-top[^;]*var\(--kh-edge-right[^;]*\s0\s+var\(--kh-edge-left/);
    assert.match(rule('.kh-row[data-row="bottom"]'), /padding:\s*0\s+var\(--kh-edge-right[^;]*var\(--kh-edge-bottom[^;]*var\(--kh-edge-left/);
    assert.doesNotMatch(html, /--kh-edge-margin/, 'no badge keeps a margin of its own from the edge');
});

test('screenPage_NoEdgeMargin_IsFlushWithTheEdge', () => {
    // A venue margin of 0 sends no --kh-edge-* at all, so the fallback is what the room sees: the
    // marquee and the badges touch the edges. A venue whose TV crops an edge sets a margin.
    const html = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'index.html'), 'utf8');
    const fallbacks = [...html.matchAll(/var\(--kh-edge-(?:top|bottom|left|right),\s*([^)]+)\)/g)].map((m) => m[1].trim());

    assert.ok(fallbacks.length >= 6, 'both rows read all their edges');
    assert.deepEqual([...new Set(fallbacks)], ['0'], 'every edge falls back to flush');
});

test('createScreenLayout_Theme_RedrawsTheLyricBarInTheVenuesSungColor', () => {
    const screen = loadScreen();
    const { layout, setClock } = layoutOn(screen);
    const bar = layout.element('lyric-progress');
    // Placed in a real row it has a width; the fake page gives none, and a bar with no room draws nothing.
    bar.clientWidth = 1280;
    const lanes = [{ color: null, spans: [{ start: 10, end: 20 }] }];

    layout.setLayout({ items: [item('lyric-progress', 'bottom', 0)] });
    layout.setTheme({ lyricsSung: '#ff8800' });
    setClock(10);
    layout.setContent('lyric-progress', { ...bars, lanes });

    const [canvas] = bar.children;
    assert.ok(canvas.fills.includes('#ff8800'), 'a lane with no color of its own takes the venue\'s');
});

test('createScreenLayout_PlacedListener_HearsEveryPass', () => {
    const screen = loadScreen();
    const { layout } = layoutOn(screen);
    const heard = [];

    layout.onPlaced((moment) => heard.push(moment));
    layout.setLayout(classic);
    layout.setState({ performanceUnderWay: true });

    assert.deepEqual(heard, ['between', 'singing']);
});

/// Between singers, Up next sits out the next-singer card (which names the same singer full size)
/// and gives its room back meanwhile; it comes back when the card goes.
test('createScreenLayout_UpNext_SitsOutTheNextSingerCard', () => {
    const screen = loadScreen();
    const { layout, rows } = layoutOn(screen);

    layout.setLayout({ items: [item('up-next', 'top', 0, { moments: ['between', 'singing'] })] });
    layout.setContent('up-next', { singer: 'Bo', song: 'Jolene' });
    assert.deepEqual(shape(rows.top), ['↔', 'up-next']);

    layout.setNextSingerCard(true);
    assert.deepEqual(shape(rows.top), [], 'out of sight, room given back');

    layout.setNextSingerCard(false);
    assert.deepEqual(shape(rows.top), ['↔', 'up-next']);
});

/// A layout whose one test component throws from `placed` while `throws` is set, its frames held
/// for the test to run one at a time, and console.error caught.
function layoutWithABadFrame() {
    const screen = loadScreen();
    const dom = createFakeDom();
    const frames = [];
    const errors = [];
    screen.console = { ...console, error: (...args) => errors.push(args.join(' ')) };
    const bad = { throws: false };
    screen.registerComponent('zz-bad-frame', {
        create: (doc) => doc.createElement('div'),
        update: () => true,
        moments: ['between', 'singing'],
        placed() { if (bad.throws) throw new Error('one bad frame'); },
    });
    let t = null;
    const layout = screen.createScreenLayout({
        doc: dom.doc, root: dom.withId('screen-layout'), rows: { top: dom.element(), bottom: dom.element() },
        wordsLayer: dom.withId('lyric-outro'), clock: () => t,
        requestFrame: (f) => { frames.push(f); return frames.length; }, ResizeObserverType: null,
    });
    layout.setLayout({ items: [{ key: 'zz-bad-frame', row: 'top', order: 0, size: 'medium', moments: ['singing'] }] });
    layout.setContent('zz-bad-frame', { any: 1 });
    layout.setWords({ firstPageAt: 10, outroFrom: 100 });
    return { layout, frames, errors, bad, setClock(at) { t = at; }, runFrame: () => frames.shift()() };
}

/// The clock-driven changes (intro to words, words to outro, a song ending) are seen only by the
/// frame loop: one throw inside a frame used to end it for the night.
test('createScreenLayout_AFrameThatThrows_KeepsTheLoopGoingAndSaysSoOnce', () => {
    const { layout, frames, errors, bad, setClock, runFrame } = layoutWithABadFrame();

    bad.throws = true;
    setClock(20);                          // the song starts: Between -> Singing, seen only by a frame
    runFrame();
    setClock(null);                        // the song ends, and that frame throws too
    runFrame();
    assert.equal(frames.length, 1, 'the next frame is still asked for');
    assert.equal(errors.length, 1, 'logged once, not every frame');
    assert.match(errors[0], /one bad frame/);

    bad.throws = false;
    setClock(20);                          // the next song starts
    runFrame();
    assert.equal(layout.moment, 'singing', 'the loop still follows the clock');
});


// --- followWordsArea: a picture carrying its own words (a CD+G) fits between the rows ---

/// The words' area and the layout as geometry only, and a ResizeObserver that fires on demand.
function wordsGeometry({ top, words, height }) {
    const words_ = { offsetTop: top, offsetHeight: words };
    const root = { clientHeight: height };
    const vars = new Map();
    const style = { setProperty(name, value) { vars.set(name, value); } };
    const observers = [];
    class FakeObserver {
        constructor(fn) { this.fn = fn; this.targets = []; observers.push(this); }
        observe(target) { this.targets.push(target); }
    }
    return { words: words_, root, style, vars, observers, FakeObserver, fire: () => observers.forEach((o) => o.fn()) };
}

test('followWordsArea_SetsTheWordsAreasDistanceFromEachEdge', () => {
    const screen = loadScreen();
    const g = wordsGeometry({ top: 160, words: 800, height: 1080 });   // a marquee row on top, a bottom row

    screen.followWordsArea({ words: g.words, root: g.root, style: g.style, ResizeObserverType: g.FakeObserver });

    assert.equal(g.vars.get('--kh-words-top'), '160px');
    assert.equal(g.vars.get('--kh-words-bottom'), '120px');
    assert.deepEqual(g.observers[0].targets, [g.words, g.root], 'it hears both the words and the layout resize');
});

test('followWordsArea_ARowThatComesOrGoes_MovesThePictureAndSaysSo', () => {
    const screen = loadScreen();
    const g = wordsGeometry({ top: 0, words: 1080, height: 1080 });
    const heard = [];

    screen.followWordsArea({ words: g.words, root: g.root, style: g.style, ResizeObserverType: g.FakeObserver, onChange: (area) => heard.push(plain(area)) });
    g.words.offsetTop = 150; g.words.offsetHeight = 930;              // the marquee comes up
    g.fire();
    g.fire();                                                          // nothing moved: not heard again

    assert.equal(g.vars.get('--kh-words-top'), '150px');
    assert.equal(g.vars.get('--kh-words-bottom'), '0px');
    assert.deepEqual(heard, [{ top: 0, bottom: 0 }, { top: 150, bottom: 0 }]);
});

test('followWordsArea_NoLayoutYet_FillsTheScreen', () => {
    const screen = loadScreen();
    const g = wordsGeometry({ top: undefined, words: undefined, height: undefined });

    screen.followWordsArea({ words: g.words, root: g.root, style: g.style, ResizeObserverType: null });

    assert.equal(g.vars.get('--kh-words-top'), '0px');
    assert.equal(g.vars.get('--kh-words-bottom'), '0px');
});

/// What the stylesheet does with them: only a CD+G, streamed or drawn, moves in between the rows.
test('stylesheet_ACdgStreamedOrDrawn_SitsBetweenTheRows', () => {
    const html = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'index.html'), 'utf8');
    const rule = (selector) => {
        const m = html.match(new RegExp(`\\n\\s*${selector.replace(/[.#-]/g, (c) => `\\${c}`)} \\{([^}]*)\\}`));
        assert.ok(m, `${selector} has a rule`);
        return m[1];
    };
    for (const selector of ['.video--pixelated', '#cdg-picture']) {
        const body = rule(selector);
        assert.match(body, /top:\s*var\(--kh-words-top, 0px\)/, `${selector} starts below the top row`);
        assert.match(body, /bottom:\s*var\(--kh-words-bottom, 0px\)/, `${selector} ends above the bottom row`);
        assert.match(body, /height:\s*calc\(100% - var\(--kh-words-top, 0px\) - var\(--kh-words-bottom, 0px\)\)/,
            `${selector} is as tall as the gap between the rows (a replaced element will not stretch to top and bottom)`);
    }
    assert.doesNotMatch(rule('.video'), /--kh-words-top/, 'a video song still fills the screen');
});

test('player_FollowsTheWordsArea_AndResizesTheDrawnCdg', () => {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const call = player.match(/followWordsArea\(\{[\s\S]*?\}\);/);

    assert.ok(call, 'player.js follows the words area');
    assert.match(call[0], /getElementById\('words'\)/);
    assert.match(call[0], /getElementById\('screen-layout'\)/);
    assert.match(call[0], /cdgPicture\.resize\(\)/);
});
