'use strict';

// The venue's idle visualisation (the host's idle visualiser): drawn in place of the placeholder image
// while nothing plays, under the "Up next" card, taken over or down by a song, and never letting the
// placeholder text ("KHost") back over the room.

const test = require('node:test');
const assert = require('node:assert/strict');
const { chromePage } = require('./screen-chrome-page.js');

const IDLE = { type: 'visualiser', enabled: true, idle: true, builtIn: 'ambient-bokeh', brightness: 90 };
const NEXT_IDLE = { ...IDLE, builtIn: 'ambient-embers' };

/// A visualiser whose state moves as the real one's does: up once shown, down once hidden.
function idlePage(options = {}) {
    const state = { drawing: null, shows: [], hides: 0, audio: [] };
    const page = chromePage({
        ...options,
        visualiser: {
            get active() { return state.drawing !== null; },
            show(look) {
                state.shows.push(look.builtIn);
                if (options.showResult === false) return Promise.resolve(false);
                state.drawing = look.builtIn;
                return Promise.resolve(true);
            },
            hide() { state.drawing = null; state.hides++; },
            setAudio(source) { state.audio.push(source); },
        },
    });
    return { ...page, state };
}

const settle = () => new Promise((resolve) => setImmediate(resolve));
const shownOver = ({ elements }) => [elements.still.hidden, elements.placeholder.hidden];

/// The host's idle draw, in its order: the look, then the clear.
function hostDrawsIdle(chrome, look = IDLE) {
    chrome.showIdleVisualiser(look);
    chrome.hideStill({});
}

/// A song loaded over the idle look and played.
function songPlaying(chrome) {
    chrome.hideStill({ forSong: true });
    chrome.songLoading();
    chrome.songVisualiser(false);
    chrome.songDrawing();
}

// ---- Given nothing plays ----

test('showIdleVisualiser_DrawsTheLook_AndTheClearAfterItLeavesThePlaceholderDown', () => {
    const page = idlePage();

    hostDrawsIdle(page.chrome);

    assert.equal(page.state.drawing, 'ambient-bokeh');
    assert.deepEqual(shownOver(page), [true, true], 'neither the picture nor "KHost" over it');
});

test('showIdleVisualiser_OverTheVenuesPicture_TakesItsPlace', () => {
    const page = idlePage({ stillSrc: 'venue.png' });

    hostDrawsIdle(page.chrome);

    assert.deepEqual([page.elements.still.getAttribute('src'), ...shownOver(page)], [null, true, true]);
});

test('showIdleVisualiser_NeverPlaysAVideo', () => {
    const { chrome, shown } = chromePage();

    chrome.showIdleVisualiser({ ...IDLE, videoUrl: 'http://host/media/backdrops/x' });

    assert.equal(shown.length, 1);
    assert.equal('videoUrl' in shown[0], false);
});

test('showIdleVisualiser_HearsTheBreakMusic', () => {
    const tap = { node: 'bed' };
    const page = idlePage({ elementAudioSource: (el) => (el.tagName === 'audio' ? tap : null) });

    hostDrawsIdle(page.chrome);

    assert.equal(page.state.audio.at(-1), tap);
});

test('showIdleVisualiser_TheNextBreakMusicTrack_IsHeardToo', () => {
    const taps = [{ node: 'first track' }, { node: 'next track' }];
    let track = 0;
    const page = idlePage({ elementAudioSource: (el) => (el.tagName === 'audio' ? taps[track] : null) });
    hostDrawsIdle(page.chrome);

    track = 1;
    for (const listener of page.background.listeners.playing) listener();

    assert.equal(page.state.audio.at(-1), taps[1]);
});

test('showIdleVisualiser_Off_ForgetsTheLook_AndThePlaceholderIsBack', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    page.chrome.showIdleVisualiser({ ...IDLE, enabled: false });

    assert.deepEqual([page.state.drawing, ...shownOver(page)], [null, true, false]);
});

test('showIdleVisualiser_ALookTheScreenCannotDraw_LeavesThePlaceholder', async () => {
    const page = idlePage({ showResult: false });

    hostDrawsIdle(page.chrome);
    await settle();

    assert.deepEqual(shownOver(page), [true, false]);
});

test('showIdleVisualiser_SentAgain_KeepsDrawingWithoutTakingItDown', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    hostDrawsIdle(page.chrome);

    assert.equal(page.state.hides, 0);
    assert.equal(page.state.drawing, 'ambient-bokeh');
});

// ---- Given the "Up next" card goes up over it ----

for (const background of ['over', 'blackout']) {
    test(`showNextSinger_${background}_OverTheIdleLook_LeavesItRunningAndThePlaceholderDown`, () => {
        const page = idlePage();
        hostDrawsIdle(page.chrome);

        page.chrome.showNextSinger({ singer: 'Ana', background });
        assert.deepEqual([page.state.drawing, ...shownOver(page)], ['ambient-bokeh', true, true]);

        page.chrome.clearNextSinger();
        assert.deepEqual([page.state.drawing, page.state.hides, ...shownOver(page)], ['ambient-bokeh', 0, true, true]);
    });
}

test('showNextSinger_Visualisation_OverTheIdleLook_StartsNoSecondOne', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { builtIn: 'spectrum-bars' } });
    page.chrome.clearNextSinger();

    assert.deepEqual(page.state.shows, ['ambient-bokeh']);
    assert.deepEqual([page.state.drawing, page.state.hides], ['ambient-bokeh', 0], 'the card going leaves it up');
});

test('showIdleVisualiser_UnderTheCardsVisualisation_TakesItOver_AndTheCardGoingLeavesIt', () => {
    const page = idlePage();
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { builtIn: 'spectrum-bars' } });

    hostDrawsIdle(page.chrome);
    page.chrome.clearNextSinger();

    assert.equal(page.state.drawing, 'ambient-bokeh');
});

// ---- Given a song loads over it ----

test('songVisualiser_TheSongsOwn_TakesTheIdleLookOver', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);
    page.chrome.songLoading();

    assert.equal(page.chrome.songVisualiser(true), true);
    page.state.drawing = 'song-look';
    page.chrome.songDrawing();

    assert.deepEqual([page.state.drawing, page.state.hides], ['song-look', 0], 'the song\'s look stays up when it plays');
});

test('songVisualiser_None_LeavesTheIdleLookUpUntilThePlay_ThenTakesItDown', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);
    page.chrome.hideStill({ forSong: true });
    page.chrome.songLoading();

    assert.equal(page.chrome.songVisualiser(false), false);
    assert.equal(page.state.drawing, 'ambient-bokeh', 'up through the load');

    page.chrome.songDrawing();
    assert.equal(page.state.drawing, null, 'never under a song that has none');
});

// ---- Given the song stops ----

test('songEnded_TheHostsLookSentDuringTheFade_IsDrawnOnceTheFadeEnds', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);
    songPlaying(page.chrome);
    page.chrome.songStopping();

    hostDrawsIdle(page.chrome, NEXT_IDLE);
    assert.deepEqual([page.state.shows, ...shownOver(page)], [['ambient-bokeh'], true, true], 'not over the fading song, nor "KHost"');

    page.chrome.songEnded();
    assert.deepEqual([page.state.drawing, ...shownOver(page)], ['ambient-embers', true, true]);
});

test('songEnded_BeforeTheHostSendsItAgain_LeavesThePlaceholderDown_AndTheHostsLookIsDrawn', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);
    songPlaying(page.chrome);
    page.chrome.songStopping();

    page.chrome.songEnded();
    assert.deepEqual([page.state.drawing, ...shownOver(page)], [null, true, true], 'black, not the last look nor "KHost"');

    hostDrawsIdle(page.chrome, NEXT_IDLE);
    assert.equal(page.state.drawing, 'ambient-embers');
});

test('songEnded_StoppedBeforeItPlayed_PutsTheIdleLookBack', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);
    page.chrome.hideStill({ forSong: true });
    page.chrome.songLoading();
    page.chrome.songStopping();

    // The fade takes down whatever the visualiser draws.
    page.state.drawing = null;
    page.chrome.songEnded();

    assert.deepEqual([page.state.drawing, ...shownOver(page)], ['ambient-bokeh', true, true]);
});

// ---- Given the host takes it away ----

test('songVisualiser_OffWithNoSongAbout_TakesTheIdleLookDown_AndThePlaceholderIsBack', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    assert.equal(page.chrome.songVisualiser(false), true);
    page.chrome.hideStill({});

    assert.deepEqual([page.state.drawing, ...shownOver(page)], [null, true, false]);
});

// The song ended, then the host found the venue no longer draws one: no song is about, so its Off is
// the venue's, and the placeholder comes back with the clear after it.
test('songVisualiser_OffAfterTheSongEnded_ForgetsTheIdleLook', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);
    songPlaying(page.chrome);
    page.chrome.songStopping();
    page.chrome.songEnded();

    page.chrome.songVisualiser(false);
    page.chrome.hideStill({});

    assert.deepEqual([page.state.drawing, ...shownOver(page)], [null, true, false]);
});

test('showStill_AnAd_CoversTheIdleLook', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    page.chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });
    page.chrome.showNextSinger({ singer: 'Ana', background: 'over' });

    assert.deepEqual([page.state.drawing, ...shownOver(page)], [null, false, true]);
});

test('showStill_TheVenuesPicture_ReplacesTheIdleLookForGood', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    page.chrome.showStill({ url: 'venue.png', scaling: 'fit' });
    page.chrome.showNextSinger({ singer: 'Ana', background: 'over' });
    page.chrome.clearNextSinger();

    assert.deepEqual([page.state.drawing, ...shownOver(page)], [null, false, true]);
});

// The host's order when a venue moves from a visualization to a blank: the blank, then the look off.
test('showIdleVisualiser_OffAfterABlank_NeverShowsThePlaceholderText', () => {
    const page = idlePage();
    hostDrawsIdle(page.chrome);

    page.chrome.hideStill({ blank: true });
    const beforeTheOff = [page.state.drawing, ...shownOver(page)];
    page.chrome.showIdleVisualiser({ type: 'visualiser', enabled: false });

    assert.deepEqual([beforeTheOff, [page.state.drawing, ...shownOver(page)]], [['ambient-bokeh', true, true], [null, true, true]]);
});
