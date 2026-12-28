'use strict';

// What the idle visualization and the "Up next" card's hear (screen-chrome.js): the page's own break
// music while it plays, else this computer's sound where the screen can hear it (break music another
// app plays), and nothing keeps listening once a song, an ad or the venue takes the look down.

const test = require('node:test');
const assert = require('node:assert/strict');
const { chromePage } = require('./screen-chrome-page.js');

const IDLE = { type: 'visualizer', enabled: true, idle: true, builtIn: 'ambient-bokeh' };
const CARD_LOOK = { type: 'visualizer', enabled: true, builtIn: 'ambient-embers' };
const BED_TAP = { node: 'bed' };

/// The screen process's side, as the chrome sees it: available or not, listened to or let go.
function fakeSystemAudio({ available = true } = {}) {
    const node = { node: 'computer' };
    const state = { available, listening: false, releases: 0, watchers: [] };
    return {
        node,
        state,
        get available() { return state.available; },
        listen() {
            if (!state.available) return null;
            state.listening = true;
            return node;
        },
        release() {
            if (!state.listening) return;
            state.listening = false;
            state.releases++;
        },
        onChange(watch) { state.watchers.push(watch); },
        becomes(value) {
            state.available = value;
            if (!value) this.release();
            for (const watch of state.watchers) watch();
        },
    };
}

/// A page whose visualizer's state moves as the real one's does, and whose break music element is
/// paused (nothing in the page playing) unless a test starts it.
function audioPage({ available = true, systemAudio = fakeSystemAudio({ available }), showResult = true } = {}) {
    const state = { drawing: null, audio: [], elementTaps: 0 };
    const page = chromePage({
        systemAudio,
        elementAudioSource: (el) => (el.tagName === 'audio' ? BED_TAP : null),
        releaseElementTap: () => { state.elementTaps++; },
        visualizer: {
            get active() { return state.drawing !== null; },
            show(look) {
                if (!showResult) return Promise.resolve(false);
                state.drawing = look.builtIn;
                return Promise.resolve(true);
            },
            hide() { state.drawing = null; },
            setAudio(source) { state.audio.push(source); },
        },
    });
    page.background.paused = true;
    return { ...page, state, systemAudio };
}

function hostDrawsIdle(chrome) {
    chrome.showIdleVisualizer(IDLE);
    chrome.hideStill({});
}

function breakMusic(page, playing) {
    page.background.paused = !playing;
    for (const listener of page.background.listeners[playing ? 'playing' : 'pause'] || []) listener();
}

const heard = (page) => page.state.audio.at(-1);

// ---- Given nothing plays in the page ----

test('showIdleVisualizer_WithNoBreakMusicInThePage_HearsTheComputer', () => {
    const page = audioPage();

    hostDrawsIdle(page.chrome);

    assert.equal(heard(page), page.systemAudio.node);
    assert.equal(page.systemAudio.state.listening, true);
});

test('showIdleVisualizer_WhereTheScreenCannotHearTheComputer_TapsTheBreakMusicElementAsBefore', () => {
    const page = audioPage({ available: false });

    hostDrawsIdle(page.chrome);

    assert.equal(heard(page), BED_TAP);
});

test('showIdleVisualizer_WithNoComputerToHear_TapsTheBreakMusicElementAsBefore', () => {
    const page = audioPage({ systemAudio: null });

    hostDrawsIdle(page.chrome);

    assert.equal(heard(page), BED_TAP);
});

test('showNextSinger_ItsVisualizationWithNoBreakMusic_HearsTheComputer', () => {
    const page = audioPage();

    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualizer: CARD_LOOK });

    assert.equal(heard(page), page.systemAudio.node);
});

// ---- Given the page's own break music plays ----

test('showIdleVisualizer_WhileThePagesBreakMusicPlays_TapsItDirectly', () => {
    const page = audioPage();
    page.background.paused = false;

    hostDrawsIdle(page.chrome);

    assert.equal(heard(page), BED_TAP);
    assert.equal(page.systemAudio.state.listening, false);
});

test('breakMusicStarting_UnderTheIdleLook_MovesItOffTheComputer', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);

    breakMusic(page, true);

    assert.equal(heard(page), BED_TAP);
    assert.deepEqual([page.systemAudio.state.listening, page.systemAudio.state.releases], [false, 1]);
});

test('breakMusicPausing_UnderTheIdleLook_HandsItToTheComputer', () => {
    const page = audioPage();
    page.background.paused = false;
    hostDrawsIdle(page.chrome);

    breakMusic(page, false);

    assert.equal(heard(page), page.systemAudio.node);
    assert.ok(page.state.elementTaps > 0, 'the break music tap is let go');
});

// ---- Given the look goes ----

test('songDrawing_StopsListeningToTheComputer', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);

    page.chrome.hideStill({ forSong: true });
    page.chrome.songLoading();
    page.chrome.songVisualizer(false);
    page.chrome.songDrawing();

    assert.deepEqual([page.systemAudio.state.listening, page.systemAudio.state.releases], [false, 1]);
});

test('songVisualizer_ASongsOwnLookTakingOver_StopsListeningToTheComputer', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);
    page.chrome.songLoading();

    page.chrome.songVisualizer(true);

    assert.equal(page.systemAudio.state.listening, false);
});

test('songVisualizer_ASongsOwnLookOverTheCards_StopsListeningToTheComputer', () => {
    const page = audioPage();
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualizer: CARD_LOOK });
    page.chrome.songLoading();

    page.chrome.songVisualizer(true);

    assert.equal(page.systemAudio.state.listening, false);
});

test('showStill_AnAd_StopsListeningToTheComputer', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);

    page.chrome.showStill({ url: 'http://host/media/ad.png', scaling: 'fit', ad: true });

    assert.equal(page.systemAudio.state.listening, false);
});

test('showIdleVisualizer_Off_StopsListeningToTheComputer', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);

    page.chrome.showIdleVisualizer({ ...IDLE, enabled: false });

    assert.equal(page.systemAudio.state.listening, false);
});

test('clearNextSinger_ItsVisualization_StopsListeningToTheComputer', () => {
    const page = audioPage();
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualizer: CARD_LOOK });

    page.chrome.clearNextSinger();

    assert.equal(page.systemAudio.state.listening, false);
});

test('clearNextSinger_OverTheIdleLook_KeepsListening', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualizer: CARD_LOOK });

    page.chrome.clearNextSinger();

    assert.deepEqual([page.systemAudio.state.listening, page.systemAudio.state.releases], [true, 0]);
});

test('showIdleVisualizer_ALookTheScreenCannotDraw_StopsListeningToTheComputer', async () => {
    const page = audioPage({ showResult: false });

    hostDrawsIdle(page.chrome);
    await new Promise((resolve) => setImmediate(resolve));

    assert.equal(page.systemAudio.state.listening, false);
});

test('songEnded_ASongStoppedBeforeItPlayed_PutsTheIdleLookBackOnTheComputer', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);
    page.chrome.songLoading();
    page.chrome.songStopping();
    // The page's stop fades the visualizer out with the song, the idle look included.
    page.visualizer.hide();
    page.state.audio.length = 0;

    page.chrome.songEnded();

    assert.deepEqual([heard(page), page.systemAudio.state.listening], [page.systemAudio.node, true]);
});

// ---- Given a song has the screen ----

/// A song loaded and playing, with no look of its own; the host then announces who is next over it.
function cardOverASong(page) {
    page.chrome.hideStill({ forSong: true });
    page.chrome.songLoading();
    page.chrome.songVisualizer(false);
    page.chrome.songDrawing();
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualizer: CARD_LOOK });
}

test('showNextSinger_ItsVisualizationOverASong_NeverListensToTheComputer', () => {
    const page = audioPage();

    cardOverASong(page);

    assert.equal(page.systemAudio.state.listening, false);
});

test('songEnded_UnderTheCardsVisualization_HearsTheComputerAgain', () => {
    const page = audioPage();
    cardOverASong(page);
    page.chrome.songStopping();

    page.chrome.songEnded();

    assert.equal(heard(page), page.systemAudio.node);
});

test('songDrawing_UnderTheCardsVisualization_StopsListeningToTheComputer', () => {
    const page = audioPage();
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualizer: CARD_LOOK });

    // The same song opened again (a key change) leaves the card up as it plays.
    page.chrome.songDrawing();

    assert.equal(page.systemAudio.state.listening, false);
});

// ---- Given the computer's sound comes or goes ----

test('systemAudioGoingAway_UnderTheIdleLook_FallsBackToTheBreakMusicElement', () => {
    const page = audioPage();
    hostDrawsIdle(page.chrome);

    page.systemAudio.becomes(false);

    assert.equal(heard(page), BED_TAP);
});

test('systemAudioArriving_UnderTheIdleLook_IsHeard', () => {
    const page = audioPage({ available: false });
    hostDrawsIdle(page.chrome);

    page.systemAudio.becomes(true);

    assert.equal(heard(page), page.systemAudio.node);
});

test('systemAudioArriving_WithNoLookUp_ListensToNothing', () => {
    const page = audioPage({ available: false });

    page.systemAudio.becomes(true);

    assert.deepEqual([page.state.audio.length, page.systemAudio.state.listening], [0, false]);
});
