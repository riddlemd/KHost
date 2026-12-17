'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, plain } = require('./load-screen.js');

/// Enough of an element for the chrome: children that know their parent, a style that keeps custom
/// properties, classes found by querySelector, and a deep clone.
function fakeElement(tagName = 'div') {
    const properties = new Map();
    return {
        tagName,
        parentNode: null,
        children: [],
        dataset: {},
        hidden: false,
        textContent: '',
        className: '',
        attributes: {},
        listeners: {},
        scrollWidth: 0,
        clientWidth: 0,
        offsetWidth: 0,
        style: {
            properties,
            animation: '',
            setProperty(name, value) { properties.set(name, String(value)); },
            removeProperty(name) { properties.delete(name); },
            getPropertyValue(name) { return properties.get(name) ?? ''; },
        },
        addEventListener(type, fn) { (this.listeners[type] ||= []).push(fn); },
        appendChild(child) { return this.insertBefore(child, null); },
        insertBefore(child, before) {
            if (child.parentNode) child.parentNode.removeChild(child);
            child.parentNode = this;
            const at = before ? this.children.indexOf(before) : -1;
            if (at < 0) this.children.push(child);
            else this.children.splice(at, 0, child);
            return child;
        },
        removeChild(child) {
            const at = this.children.indexOf(child);
            if (at >= 0) this.children.splice(at, 1);
            child.parentNode = null;
            return child;
        },
        replaceChildren(...children) {
            for (const child of this.children) child.parentNode = null;
            this.children = [];
            for (const child of children) this.appendChild(child);
        },
        get firstElementChild() { return this.children[0] ?? null; },
        get childElementCount() { return this.children.length; },
        getBoundingClientRect() { return { width: 0 }; },
        getAttribute(name) { return this.attributes[name] ?? null; },
        setAttribute(name, value) { this.attributes[name] = String(value); },
        removeAttribute(name) { delete this.attributes[name]; },
        querySelector(selector) { return find(this, (el) => `.${el.className}` === selector); },
        cloneNode() { return structuredClone({ ...this, style: null }); },
    };
}

function find(root, match) {
    for (const child of root.children || []) {
        if (match(child)) return child;
        const deeper = find(child, match);
        if (deeper) return deeper;
    }
    return null;
}

function chromePage({ stillSrc = null, visualiser = {} } = {}) {
    const screen = loadScreen();
    const nextSinger = fakeElement();
    nextSinger.hidden = true;
    nextSinger.appendChild(Object.assign(fakeElement('span'), { className: 'kh-next__singer' }));
    nextSinger.appendChild(Object.assign(fakeElement('span'), { className: 'kh-next__song' }));

    const elements = {
        still: fakeElement('img'),
        placeholder: fakeElement(),
        nextSinger,
    };
    if (stillSrc) elements.still.setAttribute('src', stillSrc);

    const root = fakeElement('html');
    const doc = {
        documentElement: root,
        getElementById: (id) => elements[id] ?? null,
        createElement: (tag) => fakeElement(tag),
    };

    const colors = [];
    const shown = [];
    const calls = [];
    const cards = [];
    const fakeVisualiser = {
        active: false,
        setLook() {},
        freeze() {},
        setAudio() {},
        show(look) { shown.push(plain(look)); return Promise.resolve(visualiser.showResult ?? true); },
        hide() { calls.push('hide'); },
        ...visualiser,
    };

    const chrome = screen.createScreenChrome({
        doc,
        overlay: { setColors: (c) => colors.push(plain(c)) },
        visualiser: fakeVisualiser,
        background: fakeElement('audio'),
        loadVisualiserLevels: () => {},
        elementAudioSource: () => null,
        releaseElementTap: () => {},
        onNextSingerCard: (up) => cards.push(up),
    });

    return { chrome, elements, root, colors, shown, calls, cards };
}

test('setScreenTheme_Colors_AreSetOnTheRootAndRemovedWhenNull', () => {
    const { chrome, root, colors } = chromePage();

    chrome.setScreenTheme({ background: '#101010', qrCodeCaption: '#202020', lyricsSung: '#ff0000', lyricsOutline: '#000000' });
    assert.equal(root.style.getPropertyValue('--screen-bg'), '#101010');
    assert.equal(root.style.getPropertyValue('--qr-caption'), '#202020');
    assert.equal(root.style.getPropertyValue('--next-panel'), '');

    chrome.setScreenTheme({ background: null, nextSingerPanel: '#303030' });
    assert.equal(root.style.getPropertyValue('--screen-bg'), '', 'null puts the page color back');
    assert.equal(root.style.getPropertyValue('--qr-caption'), '');
    assert.equal(root.style.getPropertyValue('--next-panel'), '#303030');
    assert.deepEqual(colors[0], { sung: '#ff0000', outline: '#000000' });
});

/// The card's look rides on the theme: each choice becomes the property its rule reads, and the card's
/// own look (no property) comes back when the venue sets nothing.
test('setScreenTheme_NextSingerLook_SetsTheCardsPropertiesAndClearsThemBack', () => {
    const { chrome, root } = chromePage();
    const prop = name => root.style.getPropertyValue(name);

    chrome.setScreenTheme({
        nextSingerPanelOpacity: 92,
        nextSingerPanelBlur: 'strong',
        nextSingerPanelEdge: 'thick',
        nextSingerPanelEdgeColor: '#ffff00',
        nextSingerWordEdge: 'outline',
        nextSingerWordEdgeColor: '#000000',
        nextSingerFullStrengthLines: true,
        nextSingerNameSize: 'large',
    });
    assert.equal(prop('--next-panel-opacity'), '92%');
    assert.equal(prop('--next-panel-blur'), '1.5vmin');
    assert.equal(prop('--next-panel-edge-width'), '0.6vmin');
    assert.equal(prop('--next-panel-edge'), '#ffff00');
    assert.equal(prop('--next-word-stroke'), '0.14em');
    assert.equal(prop('--next-word-edge'), '#000000');
    assert.equal(prop('--next-word-shadow'), '', 'an outline is a stroke, not a shadow');
    assert.equal(prop('--next-label-strength'), '1');
    assert.equal(prop('--next-song-strength'), '1');
    assert.equal(prop('--next-name-scale'), '1.25');

    chrome.setScreenTheme({ nextSingerWordEdge: 'glow', nextSingerPanelBlur: 'nonsense' });
    assert.match(prop('--next-word-shadow'), /0\.25em/);
    assert.equal(prop('--next-word-stroke'), '');
    for (const name of ['--next-panel-opacity', '--next-panel-blur', '--next-panel-edge-width', '--next-panel-edge',
        '--next-label-strength', '--next-song-strength', '--next-name-scale']) {
        assert.equal(prop(name), '', `${name} falls back to the card's own`);
    }
});

/// The page's own look and the host's Default must be the same card: the rules' fallbacks are today's.
test('nextSingerCard_RulesFallBackToTheCardsOwnLook', () => {
    const html = require('node:fs').readFileSync(require('node:path').join(__dirname, '../screen-ui/index.html'), 'utf8');
    assert.match(html, /var\(--next-panel-opacity, 62%\)/);
    assert.match(html, /opacity: var\(--next-label-strength, 0\.65\)/);
    assert.match(html, /opacity: var\(--next-song-strength, 0\.8\)/);
    assert.match(html, /calc\(9vmin \* var\(--next-name-scale, 1\)\)/);
});

/// The layout hears the card go up and down, so Up next can sit it out.
test('showNextSinger_AndClear_TellTheLayout', () => {
    const { chrome, cards } = chromePage({ stillSrc: 'venue.png' });

    chrome.showNextSinger({ singer: 'Bo', background: 'over' });
    chrome.clearNextSinger();
    chrome.clearNextSinger();

    assert.deepEqual(cards, [true, false], 'a second clear with the card already down says nothing');
});

test('showNextSinger_OverThePicture_ShowsTheCardAndTheVenuesStillThenClearGoesBack', () => {
    const { chrome, elements } = chromePage({ stillSrc: 'venue.png' });
    elements.still.hidden = true;

    chrome.showNextSinger({ singer: 'Ana', song: 'Hello', artist: 'Adele', background: 'sideways' });

    const card = elements.nextSinger;
    assert.equal(card.hidden, false);
    assert.equal(card.dataset.background, 'over');
    assert.equal(card.querySelector('.kh-next__singer').textContent, 'Ana');
    assert.equal(card.querySelector('.kh-next__song').textContent, 'Hello - Adele');
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [false, true]);

    chrome.showNextSinger({ singer: 'Bo', background: 'blackout' });
    assert.equal(card.querySelector('.kh-next__song').hidden, true, 'nothing queued, no song line');
    assert.equal(card.dataset.background, 'blackout');
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, true]);

    chrome.clearNextSinger();
    assert.equal(card.hidden, true);
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [false, true]);
});

test('clearNextSinger_NoStill_PutsThePlaceholderBack', () => {
    const { chrome, elements } = chromePage();

    chrome.showNextSinger({ singer: 'Ana', background: 'blackout' });
    chrome.clearNextSinger();

    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, false]);
});

// The host hides the venue's picture for a song and sends it again once the song is over, but the
// page puts it back itself the moment a stop's fade ends. It must still have the picture then, or
// the room reads "KHost" until the host's copy lands.
test('songEnded_AfterTheHostHidThePictureForTheSong_PutsTheVenuesPictureBack', () => {
    const { chrome, elements } = chromePage();

    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.hideStill({ forSong: true });
    chrome.songDrawing();
    assert.equal(elements.still.hidden, true, 'the song has the screen');

    chrome.songEnded();

    assert.deepEqual(
        [elements.still.hidden, elements.still.getAttribute('src'), elements.placeholder.hidden],
        [false, 'venue.png', true]);
});

// A song loaded straight over an ad's still keeps the ad hidden through the song, but what comes back
// at its end is the venue's picture, never the ad (it flashed until the host's own copy landed).
test('songEnded_AfterASongLoadedOverAnAdStill_PutsTheVenuesPictureBack', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });

    chrome.hideStill({ forSong: true });
    assert.equal(elements.still.getAttribute('src'), 'ad.png', 'the ad stays up until the song plays');
    chrome.songDrawing();
    chrome.songEnded();

    assert.deepEqual(
        [elements.still.hidden, elements.still.getAttribute('src'), elements.still.style.objectFit, elements.placeholder.hidden],
        [false, 'venue.png', 'cover', true]);
});

// The same at a venue with no picture (any more): the empty screen is the placeholder, not the ad.
test('songEnded_AfterASongLoadedOverAnAdStill_NoVenuePicture_PutsThePlaceholderBack', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.hideStill({});
    chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });

    chrome.hideStill({ forSong: true });
    chrome.songDrawing();
    chrome.songEnded();

    assert.deepEqual([elements.still.hidden, elements.still.getAttribute('src'), elements.placeholder.hidden], [true, null, false]);
});

// A page reloaded mid-ad is sent the venue's card and then the ad's still (the host's connect redraw).
// The ad's end is a stop, whose fade puts the venue's picture back here, ahead of the host's copy: at no
// step may the room read the placeholder ("KHost").
test('songEnded_AStillAdEndsOnAPageReloadedMidAd_PutsTheVenuesPictureBackWithNoPlaceholder', () => {
    const { chrome, elements } = chromePage();
    const seen = [];
    const look = () => seen.push([elements.still.hidden, elements.still.getAttribute('src'), elements.placeholder.hidden]);

    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });
    look();
    chrome.songEnded();
    look();

    assert.deepEqual(seen, [[false, 'ad.png', true], [false, 'venue.png', true]]);
});

// A still ad replacing a video ad: the host stops the video and puts the still up at once, which can
// land before the stop's fade has run out. The fade's end puts the venue's picture back for what it
// stopped, never over a still sent after the stop.
test('songEnded_AnAdStillSentDuringTheStopsFade_StaysUp', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.hideStill({ forSong: true });
    chrome.songDrawing(); // the video ad plays

    chrome.songStopping();
    chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });
    chrome.songEnded();

    assert.deepEqual(
        [elements.still.hidden, elements.still.getAttribute('src'), elements.placeholder.hidden],
        [false, 'ad.png', true]);
});

// Control: an ad still up before the stop (the ad's own end) still gives way to the venue's picture.
test('songEnded_AnAdStillUpBeforeTheStop_GivesWayToTheVenuesPicture', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });

    chrome.songStopping();
    chrome.songEnded();

    assert.equal(elements.still.getAttribute('src'), 'venue.png');
});

// A play during the fade takes the song back; its own later stop is judged afresh.
test('songEnded_APlayDuringTheFadeThenAStop_PutsTheVenuesPictureBackOverTheAdTheSongCovered', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fill' });
    chrome.songStopping();
    chrome.showStill({ url: 'ad.png', scaling: 'fit', ad: true });
    chrome.songDrawing(); // a song loaded over the ad plays

    chrome.songStopping();
    chrome.songEnded();

    assert.equal(elements.still.getAttribute('src'), 'venue.png');
});

test('hideStill_PictureGone_ForgetsItSoTheEmptyScreenIsThePlaceholder', () => {
    const { chrome, elements } = chromePage();

    chrome.showStill({ url: 'venue.png', scaling: 'contain' });
    chrome.hideStill({});

    assert.deepEqual([elements.still.hidden, elements.still.getAttribute('src'), elements.placeholder.hidden], [true, null, false]);

    chrome.songEnded();
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, false], 'nothing to put back');
});

test('showStill_Scaling_FitsThePictureAndUnknownScalingContainsIt', () => {
    const { chrome, elements } = chromePage();

    chrome.showStill({ url: 'a.png', scaling: 'fill' });
    assert.equal(elements.still.style.objectFit, 'cover');

    chrome.showStill({ url: 'a.png', scaling: 'sideways' });
    assert.equal(elements.still.style.objectFit, 'contain');
});

// Between the host's hide and the song's first picture the screen would otherwise be empty, and
// the page used to put "KHost" there: the venue's picture stays up until the song draws.
test('hideStill_ForASong_KeepsThePictureUpUntilTheSongDraws', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fit' });

    chrome.hideStill({ forSong: true });
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [false, true], 'picture, never "KHost"');

    chrome.songDrawing();
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, true]);
});

// The picture sits above the song, so holding it through the song must not let it cover the song.
test('nextSinger_DuringASong_NeverPutsTheHeldPictureOverTheSong', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'contain' });
    chrome.hideStill({ forSong: true });
    chrome.songDrawing();

    chrome.showNextSinger({ singer: 'Ana', background: 'over' });
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, true], 'card over the song');

    chrome.clearNextSinger();
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, true], 'the song again, nothing over it');
});

// A song that runs to its end has no fade to finish, so the host's picture is what ends it.
test('showStill_AfterASongEndedOnItsOwn_IsTheIdlePictureAgain', () => {
    const { chrome, elements } = chromePage();

    chrome.showStill({ url: 'venue.png', scaling: 'contain' });
    chrome.showNextSinger({ singer: 'Ana', background: 'over' });

    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [false, true]);
});

// A song ending under the card brings the venue's picture back: it is drawn behind the card, which
// stays up (the host takes it down outright, or the next song does).
test('showStill_WithTheCardUp_KeepsTheCard_AndDrawsThePictureBehindIt', () => {
    const { chrome, elements } = chromePage();
    chrome.showNextSinger({ singer: 'Ana', background: 'over' });

    chrome.showStill({ url: 'venue.png', scaling: 'fit' });

    assert.equal(elements.nextSinger.hidden, false);
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [false, true]);
});

// Black or a visualisation replaces the venue's picture while the card is up; the picture that
// arrives meanwhile waits behind it for the card to go.
test('showStill_UnderABlackoutCard_StaysHiddenUntilTheCardGoes', () => {
    const { chrome, elements } = chromePage();
    chrome.showNextSinger({ singer: 'Ana', background: 'blackout' });

    chrome.showStill({ url: 'venue.png', scaling: 'fit' });
    assert.deepEqual([elements.nextSinger.hidden, elements.still.hidden, elements.placeholder.hidden], [false, true, true]);

    chrome.clearNextSinger();
    assert.deepEqual([elements.still.hidden, elements.still.getAttribute('src'), elements.placeholder.hidden], [false, 'venue.png', true]);
});

test('hideStill_UnderABlackoutCard_LeavesTheScreenBlack', () => {
    const { chrome, elements } = chromePage({ stillSrc: 'venue.png' });
    chrome.showNextSinger({ singer: 'Ana', background: 'blackout' });

    chrome.hideStill({});

    assert.deepEqual([elements.nextSinger.hidden, elements.still.hidden, elements.placeholder.hidden], [false, true, true]);
});

// The next song loading leaves the card up: it goes when the song plays, so the room sees card then
// song, never the venue's picture or the placeholder for the moment in between.
test('songLoading_CardUp_KeepsTheCardUntilTheSongPlays', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fit' });
    chrome.showNextSinger({ singer: 'Ana', background: 'over' });

    chrome.hideStill({ forSong: true });
    chrome.songLoading();
    assert.deepEqual([elements.nextSinger.hidden, elements.placeholder.hidden], [false, true]);

    chrome.songDrawing();
    assert.deepEqual([elements.nextSinger.hidden, elements.still.hidden, elements.placeholder.hidden], [true, true, true]);
});

test('songLoading_BlackoutCard_ShowsNeitherThePictureNorThePlaceholderBeforeTheSong', () => {
    const { chrome, elements } = chromePage();
    chrome.showStill({ url: 'venue.png', scaling: 'fit' });
    chrome.showNextSinger({ singer: 'Ana', background: 'blackout' });

    chrome.hideStill({ forSong: true });
    chrome.songLoading();
    assert.deepEqual([elements.nextSinger.hidden, elements.still.hidden, elements.placeholder.hidden], [false, true, true]);

    chrome.songDrawing();
    assert.deepEqual([elements.nextSinger.hidden, elements.still.hidden, elements.placeholder.hidden], [true, true, true]);
});

// The song's own visualiser arrives between its load and its play: the card hands its visualiser
// over rather than hiding it from under the song when it goes.
test('songVisualiser_WhileTheCardsIsUp_IsHandedOverAndNotHiddenAtPlay', async () => {
    const { chrome, calls } = chromePage();
    chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { preset: 'x' } });
    chrome.songLoading();

    assert.equal(chrome.songVisualiser(true), true, 'the song draws its own');
    chrome.songDrawing();

    assert.deepEqual(calls, [], 'the song\'s visualiser stays up');
});

// A song with no visualiser leaves the card's up until it plays, then the card takes it down.
test('songVisualiser_OffWhileTheCardsIsUp_LeavesTheCardsUntilThePlay', async () => {
    const { chrome, calls } = chromePage();
    chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { preset: 'x' } });
    chrome.songLoading();

    assert.equal(chrome.songVisualiser(false), false, 'the card\'s stays up for now');
    assert.deepEqual(calls, []);

    chrome.songDrawing();
    assert.deepEqual(calls, ['hide']);
});

test('songVisualiser_NoCardVisualiser_IsTheSongsToDraw', () => {
    const { chrome } = chromePage();
    assert.equal(chrome.songVisualiser(true), true);
    assert.equal(chrome.songVisualiser(false), true);
});

// Stopped before it ever played: nobody took the screen, so the card stays for the next song.
test('songEnded_BeforeTheLoadedSongPlayed_LeavesTheCardUp', () => {
    const { chrome, elements } = chromePage();
    chrome.showNextSinger({ singer: 'Ana', background: 'over' });
    chrome.songLoading();

    chrome.songEnded();
    chrome.songDrawing();

    assert.equal(elements.nextSinger.hidden, false);
});

test('showNextSinger_Visualisation_DrawsTheLookWithoutAVideoAndFallsBackWhenItCannot', async () => {
    const { chrome, elements, shown, calls } = chromePage({ visualiser: { showResult: false } });

    chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { preset: 'x', videoUrl: 'v.mp4' } });
    assert.deepEqual(shown, [{ preset: 'x' }], 'the card never plays a video');
    assert.equal(elements.nextSinger.dataset.background, 'visualisation');

    await new Promise((resolve) => setImmediate(resolve));
    assert.equal(elements.nextSinger.dataset.background, 'over', 'one that cannot be drawn leaves the card over the picture');
    assert.equal(elements.placeholder.hidden, false);

    chrome.clearNextSinger();
    assert.deepEqual(calls, [], 'the card no longer owns a visualiser to take down');
});

test('clearNextSinger_CardVisualisationUp_TakesItDownButLeavesASongsAlone', async () => {
    const page = chromePage();
    page.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { preset: 'x' } });
    page.chrome.clearNextSinger();
    assert.deepEqual(page.calls, ['hide']);

    const song = chromePage({ visualiser: { active: true } });
    song.chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { preset: 'x' } });
    song.chrome.clearNextSinger();
    assert.deepEqual([song.shown, song.calls], [[], []], 'a song\'s visualiser is the song\'s');
});

test('clearNextSinger_CardAlreadyDown_LeavesThePictureAlone', () => {
    const { chrome, elements } = chromePage();
    elements.placeholder.hidden = true;

    chrome.clearNextSinger();

    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [false, true], 'a song playing keeps its screen');
});

test('showNextSinger_VisualisationThatDraws_StaysUntilAnotherAnnouncementTakesItDown', async () => {
    const { chrome, elements, calls } = chromePage();

    chrome.showNextSinger({ singer: 'Ana', background: 'visualisation', visualiser: { preset: 'x' } });
    await new Promise((resolve) => setImmediate(resolve));
    assert.equal(elements.nextSinger.dataset.background, 'visualisation');
    assert.deepEqual([elements.still.hidden, elements.placeholder.hidden], [true, true]);

    chrome.showNextSinger({ singer: 'Bo', background: 'over' });
    assert.deepEqual(calls, ['hide']);
});

