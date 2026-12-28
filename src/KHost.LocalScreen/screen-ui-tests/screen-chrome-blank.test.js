'use strict';

// A venue that shows a blank screen while nothing plays: no picture and no placeholder text ("KHost"),
// kept through songs and the "Up next" card, with an ad's still shown over it.

const test = require('node:test');
const assert = require('node:assert/strict');
const { chromePage } = require('./screen-chrome-page.js');

const shownOver = ({ elements }) => [elements.still.hidden, elements.placeholder.hidden];

/// A song loaded and played, then stopped and faded out.
function songPlayedAndEnded(chrome) {
    chrome.hideStill({ forSong: true });
    chrome.songLoading();
    chrome.songVisualizer(false);
    chrome.songDrawing();
    chrome.songStopping();
    chrome.songEnded();
}

// ---- Given nothing plays ----

test('hideStill_Blank_ShowsNoPlaceholderText', () => {
    const page = chromePage();

    page.chrome.hideStill({ blank: true });

    assert.deepEqual(shownOver(page), [true, true]);
});

test('hideStill_Blank_TakesTheVenuesPictureDown', () => {
    const page = chromePage({ stillSrc: 'venue.png' });

    page.chrome.hideStill({ blank: true });

    assert.deepEqual([page.elements.still.getAttribute('src'), ...shownOver(page)], [null, true, true]);
});

test('hideStill_PlainAfterTheBlank_PutsThePlaceholderTextBack', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });

    page.chrome.hideStill({});

    assert.deepEqual(shownOver(page), [true, false]);
});

test('showStill_TheVenuesPicture_EndsTheBlank', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });

    page.chrome.showStill({ url: 'venue.png', scaling: 'fit' });
    page.chrome.songStopping();
    page.chrome.songEnded();

    assert.deepEqual(shownOver(page), [false, true]);
});

// ---- Given a song or the card ----

test('songEnded_AfterASongOverTheBlank_StaysBlank', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });

    songPlayedAndEnded(page.chrome);

    assert.deepEqual(shownOver(page), [true, true]);
});

test('showNextSinger_Over_SitsOverTheBlank_AndItsGoingLeavesItBlank', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });

    page.chrome.showNextSinger({ singer: 'Ana', background: 'over' });
    const underTheCard = shownOver(page);
    page.chrome.clearNextSinger();

    assert.deepEqual([underTheCard, shownOver(page)], [[true, true], [true, true]]);
});

// ---- Given an ad's still ----

test('showStill_AnAd_ShowsOverTheBlank', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });

    page.chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });

    assert.deepEqual([page.elements.still.getAttribute('src'), ...shownOver(page)], ['ad.png', false, true]);
});

test('showNextSinger_Over_DuringAnAdOverTheBlank_KeepsTheAd', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });
    page.chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });

    page.chrome.showNextSinger({ singer: 'Ana', background: 'over' });

    assert.deepEqual(shownOver(page), [false, true]);
});

test('songEnded_AfterAnAdOverTheBlank_StaysBlank', () => {
    const page = chromePage();
    page.chrome.hideStill({ blank: true });
    page.chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });

    page.chrome.songStopping();
    page.chrome.songEnded();

    assert.deepEqual(shownOver(page), [true, true]);
});

// A page reloaded mid-ad learns of the blank from the ad itself.
test('songEnded_AfterAnAdCarryingTheBlank_LeavesAJoinerBlank', () => {
    const page = chromePage();
    page.chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true, blank: true });

    page.chrome.songStopping();
    page.chrome.songEnded();

    assert.deepEqual(shownOver(page), [true, true]);
});

test('songEnded_AfterAnAdCarryingNoBlank_LeavesAJoinerOnThePlaceholderText', () => {
    const page = chromePage();
    page.chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true, blank: false });

    page.chrome.songStopping();
    page.chrome.songEnded();

    assert.deepEqual(shownOver(page), [true, false]);
});
