'use strict';

// Each component on its own: built once from the registry, then redrawn from content alone, the way
// the layout drives it. Where it goes is the layout's (screen-layout.test.js).

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen, plain } = require('./load-screen.js');
const { createFakeDom, text } = require('./fake-dom.js');

/// One component built on a fake page; `draw(content)` is the layout's update call.
function component(key, ctx = {}) {
    const screen = loadScreen();
    const dom = createFakeDom();
    const registration = screen.screenComponent(key);
    const fullCtx = { doc: dom.doc, theme: {}, clock: () => null, requestFrame: () => 0, ...ctx };
    const element = registration.create(dom.doc, fullCtx);
    return {
        screen,
        dom,
        registration,
        element,
        draw: (content) => registration.update(element, content, fullCtx),
    };
}

test('registry_HoldsEveryComponentInTheHostsOrderWithItsKindAndMoments', () => {
    const screen = loadScreen();
    const all = [...screen.$('SCREEN_COMPONENTS').values()].map((c) => plain({ key: c.key, band: c.band, sized: c.sized, moments: c.moments, hiddenIn: c.hiddenIn }));
    const none = [];

    assert.deepEqual(all, [
        { key: 'marquee', band: true, sized: false, moments: ['between', 'singing'], hiddenIn: none },
        { key: 'lyric-progress', band: true, sized: true, moments: ['singing'], hiddenIn: none },
        { key: 'guest-qr-code', band: false, sized: true, moments: ['between', 'singing'], hiddenIn: none },
        { key: 'song-title', band: false, sized: true, moments: ['singing'], hiddenIn: ['intro'] },
        { key: 'singer-name', band: false, sized: true, moments: ['singing'], hiddenIn: none },
        { key: 'up-next', band: false, sized: true, moments: ['between', 'singing'], hiddenIn: ['next-singer-card'] },
        { key: 'break-music-card', band: false, sized: true, moments: ['between'], hiddenIn: none },
        { key: 'venue-logo', band: false, sized: true, moments: ['between', 'singing'], hiddenIn: none },
        { key: 'host-logo', band: false, sized: true, moments: ['between', 'singing'], hiddenIn: none },
    ]);
});

test('registerComponent_NeedsCreateAndUpdate_AndUnknownKeysAreNull', () => {
    const screen = loadScreen();

    assert.throws(() => screen.registerComponent('half', { create: () => ({}) }), /needs create and update/);
    assert.equal(screen.screenComponent('mystery'), null);

    screen.registerComponent('test-badge', { create: () => ({}), update: () => true, moments: ['singing', 'break', 'nonsense', 'between'], hiddenIn: ['outro', 'between'] });
    assert.deepEqual(plain(screen.screenComponent('test-badge').moments), ['between', 'singing'], 'kept in the night\'s order, only real moments');
    assert.deepEqual(plain(screen.screenComponent('test-badge').hiddenIn), ['outro'], 'only the screen\'s own parts');
    assert.equal(screen.screenComponent('test-badge').band, false);
});

test('marquee_NothingToSay_HidesTheBandAndSaysSo', () => {
    const { element, draw } = component('marquee');

    assert.equal(draw({ message: 'Welcome' }), true);
    assert.equal(element.hidden, false);

    assert.equal(draw({ entries: [], message: '' }), false, 'no singers and no message');
    assert.equal(element.hidden, true);
    assert.equal(draw(null), false);
});

test('marquee_Entries_DrawTwoLabelledCopiesWithColoredChipsAndDividers', () => {
    const { element, draw } = component('marquee');

    draw({
        dividerGlyph: '*',
        message: 'Tip your host',
        entries: [
            { kind: 'singer', text: 'Ana' },
            { kind: 'other', text: ' - ' },
            { kind: 'song', text: 'Hello' },
            { kind: 'separator', text: '' },
            { kind: 'singer', text: 'Bo' },
        ],
    });

    const track = element.querySelector('.kh-marquee__track');
    assert.equal(track.children.length, 2);
    assert.equal(text(track.children[0]), text(track.children[1]), 'every copy carries the same content');
    assert.equal(text(track.children[0]), 'Up next|Ana| - |Hello|*|Bo|*|Tip your host');
    assert.deepEqual(track.children[0].children.map((c) => c.className),
        ['marquee-label', 'marquee-singer', '', 'marquee-song', 'marquee-sep', 'marquee-singer', 'marquee-sep', 'marquee-message']);
    assert.equal(element.dataset.pinned, 'false');
});

test('marquee_PinnedLabel_IsLeftOutOfTheScrollingCopies', () => {
    const { element, draw } = component('marquee');

    draw({ pinLabel: true, entries: [{ kind: 'singer', text: 'Ana' }] });

    assert.equal(text(element.querySelector('.kh-marquee__track').children[0]), 'Ana');
    assert.equal(element.dataset.pinned, 'true');
});

test('marquee_Colors_AreSetAsCssVariablesAndRemovedWhenUnset', () => {
    const { element, draw } = component('marquee');
    const variable = (name) => element.style.getPropertyValue(name);

    draw({
        message: 'Hi',
        backgroundColor: '#112233', textColor: '#445566', singerColor: '#aa0000', songColor: '#00aa00',
        dividerColor: '#0000aa', backgroundOpacityPercent: 150,
    });
    assert.deepEqual(
        ['--marquee-bg', '--marquee-fg', '--marquee-singer-fg', '--marquee-song-fg', '--marquee-sep-fg', '--marquee-sep-opacity', '--marquee-bg-opacity'].map(variable),
        ['#112233', '#445566', '#aa0000', '#00aa00', '#0000aa', '1', '1']);

    draw({ message: 'Hi', backgroundOpacityPercent: 0 });
    assert.equal(variable('--marquee-bg-opacity'), '0', 'zero is a real choice');
    assert.equal(variable('--marquee-bg'), '#000000');
    assert.equal(variable('--marquee-fg'), '#f2f2f5');
    for (const name of ['--marquee-singer-fg', '--marquee-song-fg', '--marquee-sep-fg', '--marquee-sep-opacity'])
        assert.equal(variable(name), '', `${name} is removed`);

    draw({ message: 'Hi', backgroundOpacityPercent: -20 });
    assert.equal(variable('--marquee-bg-opacity'), '0');

    draw({ message: 'Hi' });
    assert.equal(variable('--marquee-bg-opacity'), '', 'never chosen');
});

test('marquee_FontSize_IsClampedAndUnsetAtZero', () => {
    const { element, draw } = component('marquee');
    const sizeFor = (fontSizePixels) => {
        draw({ message: 'Hi', fontSizePixels });
        return element.style.getPropertyValue('--marquee-font-size');
    };

    assert.deepEqual([sizeFor(200), sizeFor(5), sizeFor(40), sizeFor(96), sizeFor(12), sizeFor(0)],
        ['96px', '12px', '40px', '96px', '12px', '']);
});

test('marquee_LapDuration_FollowsTheSpeed', () => {
    const { element, draw } = component('marquee');
    const track = element.querySelector('.kh-marquee__track');
    const durationFor = (scrollWidth, scrollSpeed) => {
        track.scrollWidth = scrollWidth;
        draw({ message: `Hi ${scrollWidth} ${scrollSpeed}`, scrollSpeed });
        return element.style.getPropertyValue('--marquee-duration');
    };

    assert.equal(durationFor(1800, 90), '10s', 'one copy of two is 900px at 90px a second');
    assert.equal(durationFor(1800, 0), '10s', 'unset is the default speed');
    assert.equal(durationFor(180, 90), '1s', 'a short line moves at the chosen speed too, not held to a minimum lap');
    assert.equal(durationFor(8000, 1000), '10s', 'a speed past the cap is held to it');
});

test('marquee_ColorOnlyResend_KeepsTheSameNodesSoTheScrollRunsOn', () => {
    const { element, draw } = component('marquee');
    const track = element.querySelector('.kh-marquee__track');
    const entries = [{ kind: 'singer', text: 'Ana' }];

    draw({ entries, textColor: '#111111' });
    const first = track.children[0];
    draw({ entries, textColor: '#222222' });
    assert.equal(track.children[0], first);

    draw({ entries: [{ kind: 'singer', text: 'Bo' }] });
    assert.notEqual(track.children[0], first);
});

/// A track whose scroll the test can place: how far through its lap the running animation is.
function scrollingTrack(element) {
    const track = element.querySelector('.kh-marquee__track');
    track.lapProgress = null;
    track.getAnimations = () => (track.lapProgress === null
        ? []
        : [{ effect: { getComputedTiming: () => ({ progress: track.lapProgress }) } }]);
    return track;
}

test('marquee_NewWords_KeepTheBandWhereItWas_InsteadOfJumpingBack', () => {
    const { element, draw } = component('marquee');
    const track = scrollingTrack(element);
    track.scrollWidth = 1800; // two 900px copies: a 10s lap at the default speed

    draw({ message: '3 singers tonight' });
    assert.equal(track.style.animationDelay || '0s', '0s', 'a band just shown starts from its beginning');

    track.lapProgress = 0.5; // 450px along
    draw({ message: '4 singers tonight' });
    assert.equal(track.style.animationDelay, '-5s', 'same 450px along the new words');

    // Shorter words: 225px along the old 900px copy is half way along the new 450px one (a 5s lap).
    track.scrollWidth = 900;
    track.lapProgress = 0.25;
    draw({ message: '5 singers' });
    assert.equal(track.style.animationDelay, '-2.5s');
});

test('marquee_ANewSpeed_KeepsTheBandWhereItWas', () => {
    const { element, draw } = component('marquee');
    const track = scrollingTrack(element);
    track.scrollWidth = 1800;

    draw({ message: 'Hi', scrollSpeed: 90 });
    track.lapProgress = 0.5;
    draw({ message: 'Hi', scrollSpeed: 180 });

    assert.equal(element.style.getPropertyValue('--marquee-duration'), '5s');
    assert.equal(track.style.animationDelay, '-2.5s', 'half way through the same copy, at the new pace');
});

test('marquee_WideBand_TilesEnoughCopiesToCoverIt', () => {
    const { element, draw } = component('marquee');
    const track = element.querySelector('.kh-marquee__track');
    element.querySelector('.kh-marquee__viewport').clientWidth = 1000;

    draw({ message: 'Hi' });
    track.children[0].rect = { left: 0, top: 0, width: 300, height: 20 };
    element.style.setProperty('--marquee-duration', '');
    draw({ message: 'Hi', textColor: '#000' });

    assert.equal(track.children.length, 5, 'four to cover a 1000px band with 300px copies, one more arriving');
    assert.equal(element.style.getPropertyValue('--marquee-copies'), '5');
});

/// A band 1000px wide whose one copy is `copyWidth` across, scrolling at 100px a second.
function oncePerPassBand(copyWidth) {
    const { element, draw } = component('marquee');
    const track = scrollingTrack(element);
    element.querySelector('.kh-marquee__viewport').clientWidth = 1000;
    track.scrollWidth = copyWidth;
    return { element, track, draw: (message) => draw({ message, scrollSpeed: 100, oncePerPass: true }) };
}

test('marquee_OncePerPass_DrawsOneCopyThatCrossesTheWholeBand', () => {
    const { element, track, draw } = oncePerPassBand(300);

    draw('1. Ana');

    assert.equal(track.children.length, 1, 'one copy, not tiled across the band');
    assert.equal(element.dataset.repeat, 'once');
    assert.equal(element.style.getPropertyValue('--marquee-copies'), '1');
    assert.equal(element.style.getPropertyValue('--marquee-enter'), '1000px', 'enters at the far edge');
    assert.equal(element.style.getPropertyValue('--marquee-duration'), '13s', 'the band and the copy: 1300px at 100px a second');
});

test('marquee_OncePerPass_FirstShowsWithTheTextAtTheNearEdge', () => {
    const { track, draw } = oncePerPassBand(300);

    draw('1. Ana');

    // 1000px of the 1300px pass is the text coming in from the far edge: skipped, as the tiled band
    // first shows its text at the near edge too.
    assert.equal(track.style.animationDelay, '-10s');
});

test('marquee_OncePerPass_NewWords_KeepTheTextWhereItStands', () => {
    const { element, track, draw } = oncePerPassBand(300);
    draw('1. Ana');

    // 1050px into the 1300px pass: the text's start is 50px past the near edge.
    track.lapProgress = 1050 / 1300;
    track.scrollWidth = 500;
    draw('1. Ana • 2. Bo');

    assert.equal(element.style.getPropertyValue('--marquee-duration'), '15s');
    assert.equal(track.style.animationDelay, '-10.5s', 'still 50px past the near edge, 1050px into the new 1500px pass');
});

/// The venue's speed is pixels a second whatever the mode or the line's length: a lap's distance
/// over its duration is always the chosen speed.
test('marquee_EveryModeAndLength_MovesAtTheVenuesSpeed', () => {
    const pace = (oncePerPass, copyWidth) => {
        const { element, draw } = component('marquee');
        const track = element.querySelector('.kh-marquee__track');
        element.querySelector('.kh-marquee__viewport').clientWidth = 1280;
        // The track as drawn: one copy once per pass, two (the fake page measures no copy width, so
        // no more are tiled) when repeating.
        track.scrollWidth = oncePerPass ? copyWidth : copyWidth * 2;
        draw({ message: `Hi ${copyWidth}`, scrollSpeed: 200, oncePerPass });
        assert.equal(element.style.getPropertyValue('--marquee-copies'), oncePerPass ? '1' : '2');
        const seconds = parseFloat(element.style.getPropertyValue('--marquee-duration'));
        const distance = oncePerPass ? 1280 + copyWidth : copyWidth;
        return Math.round(distance / seconds);
    };

    for (const once of [false, true])
        for (const width of [270, 900, 2400])
            assert.equal(pace(once, width), 200, `${once ? 'once per pass' : 'repeating'}, a ${width}px line`);
});

test('marquee_SwitchingBetweenModes_RetilesAndStartsAtTheNearEdge', () => {
    const { element, draw } = component('marquee');
    const track = scrollingTrack(element);
    element.querySelector('.kh-marquee__viewport').clientWidth = 1000;
    track.scrollWidth = 600;

    draw({ message: 'Hi', scrollSpeed: 100 });
    assert.equal(element.dataset.repeat, 'fill');
    assert.equal(track.children.length, 2);

    track.lapProgress = 0.5;
    draw({ message: 'Hi', scrollSpeed: 100, oncePerPass: true });
    assert.equal(track.children.length, 1);
    assert.equal(track.style.animationDelay, '-10s', 'a tiled lap says nothing of where one copy stands: 1000px of 1300px');

    draw({ message: 'Hi', scrollSpeed: 100 });
    assert.equal(element.dataset.repeat, 'fill');
    assert.equal(element.style.getPropertyValue('--marquee-enter'), '', 'the tiled band has no far edge to enter from');
    assert.equal(track.children.length, 2);
});

test('indexHtml_OncePerPass_ScrollsFromTheFarEdgeAndHoldsStillForReducedMotion', () => {
    const html = require('node:fs').readFileSync(require('node:path').join(__dirname, '..', 'screen-ui', 'index.html'), 'utf8');

    assert.match(html, /\.kh-marquee\[data-repeat="once"\] \.kh-marquee__track \{ animation-name: marquee-pass; \}/);
    assert.match(html, /@keyframes marquee-pass \{\s*from \{ transform: translateX\(var\(--marquee-enter, 100vw\)\); \}\s*to\s+\{ transform: translateX\(-100%\); \}/);
    // The once rule outranks the plain one, so reduced motion must name it too or the text is left off-screen.
    const reduced = html.slice(html.indexOf('@media (prefers-reduced-motion: reduce)'));
    assert.match(reduced.slice(0, reduced.indexOf('{ animation: none; }')), /\.kh-marquee\[data-repeat="once"\] \.kh-marquee__track\s*$/);
});

test('guestQrCode_Code_DrawsItsPictureQuietZoneAndCaption', () => {
    const { element, draw } = component('guest-qr-code');
    const [image, caption] = element.children;

    assert.equal(draw({ imageUrl: 'qr.svg', modules: 29, safeZone: 4, caption: 'Scan me' }), true);
    assert.equal(element.className, 'kh-qr');
    assert.equal(image.getAttribute('src'), 'qr.svg');
    assert.equal(element.style.getPropertyValue('--kh-qr-modules'), '29');
    assert.equal(element.style.getPropertyValue('--kh-qr-safezone'), '4');
    assert.deepEqual([caption.textContent, caption.hidden], ['Scan me', false]);

    draw({ imageUrl: 'qr2.svg' });
    assert.equal(image.getAttribute('src'), 'qr2.svg');
    assert.equal(caption.hidden, true, 'no caption, no figcaption');
    assert.equal(element.style.getPropertyValue('--kh-qr-modules'), '');

    assert.equal(draw(null), false);
    assert.equal(draw({ imageUrl: '' }), false);
});

test('breakMusicCard_Track_ShowsTitleAndArtist', () => {
    const { element, draw } = component('break-music-card');
    const [title, artist] = element.children;

    assert.equal(draw({ title: 'Slow Signal', artist: 'Harbour Lights' }), true);
    assert.equal(element.className, 'kh-break-music');
    assert.deepEqual([title.textContent, artist.textContent, artist.hidden], ['Slow Signal', 'Harbour Lights', false]);

    draw({ title: 'Advert' });
    assert.equal(artist.hidden, true, 'no artist, no second line');

    assert.equal(draw({ title: '' }), false, 'no title, no card');
    assert.equal(draw(null), false);
});

test('songTitle_SingerName_UpNext_AreChipsWithALabelAndTheirLines', () => {
    const lines = (chip) => chip.children.filter((c) => !c.hidden).map((c) => c.textContent);

    const song = component('song-title');
    assert.equal(song.draw({ title: 'Neon Harbour', artist: 'The Static Hours' }), true);
    assert.equal(song.element.className, 'kh-chip kh-chip--song');
    assert.deepEqual(lines(song.element), ['Now singing', 'Neon Harbour', 'The Static Hours']);
    song.draw({ title: 'Neon Harbour', artist: null });
    assert.deepEqual(lines(song.element), ['Now singing', 'Neon Harbour'], 'no artist, no second line');

    const singer = component('singer-name');
    assert.equal(singer.draw({ name: 'Jess' }), true);
    assert.equal(singer.element.className, 'kh-chip kh-chip--singer');
    assert.deepEqual(lines(singer.element), ['On the mic', 'Jess']);

    const next = component('up-next');
    assert.equal(next.draw({ singer: 'Marco', song: 'Paper Comets' }), true);
    assert.equal(next.element.className, 'kh-chip kh-chip--next');
    assert.deepEqual(lines(next.element), ['Up next', 'Marco', 'Paper Comets']);
    assert.equal(next.draw(null), false);
    assert.equal(next.draw({ singer: '' }), false);
});

test('songTitle_SingerName_UpNext_HoldTheirRoomWithAPlaceholderOfTheSameShape', () => {
    for (const key of ['song-title', 'singer-name', 'up-next']) {
        const { registration, draw } = component(key);
        assert.ok(registration.placeholder, `${key} has a placeholder`);
        assert.equal(draw(registration.placeholder), true, `${key}'s placeholder draws`);
    }
});

test('venueLogo_Image_IsTheVenuesAndHidesWhenItWillNotLoad', () => {
    let refreshed = 0;
    const { element, draw } = component('venue-logo', { refresh: () => { refreshed++; } });

    assert.equal(draw({ imageUrl: 'logo.png' }), true);
    assert.deepEqual([element.tagName, element.className, element.getAttribute('src'), element.alt], ['img', 'kh-logo', 'logo.png', '']);

    element.dispatch('error');
    assert.deepEqual([element.hidden, refreshed], [true, 1], 'a broken image is nothing to show; the layout is asked to look again');

    draw({ imageUrl: 'other.png' });
    assert.equal(element.hidden, false, 'a new picture gets its chance');
    assert.equal(draw(null), false);
});

test('venueLogo_FailedOnce_TheSamePictureSentAgain_IsTriedAgain', () => {
    const { element, draw } = component('venue-logo', { refresh: () => {} });
    const url = 'http://127.0.0.1:5251/image/7';
    let loads = 0;
    const setAttribute = element.setAttribute.bind(element);
    element.setAttribute = (name, value) => { if (name === 'src') loads++; setAttribute(name, value); };

    draw({ imageUrl: url });
    element.dispatch('error');             // one failed load: a share not mounted yet, the host busy
    assert.equal(element.hidden, true);

    draw({ imageUrl: url });               // the host redraws the venue: same picture, same URL
    assert.deepEqual([element.hidden, loads, element.getAttribute('src')], [false, 2, url], 'loaded again, not hidden for the night');

    draw({ imageUrl: url });
    assert.equal(loads, 2, 'a logo that loaded is not fetched again on every redraw');
});

test('hostLogo_Image_IsTheHostsAndHidesWhenItWillNotLoad', () => {
    let refreshed = 0;
    const { element, draw } = component('host-logo', { refresh: () => { refreshed++; } });

    assert.equal(draw({ imageUrl: 'kj.png' }), true);
    assert.deepEqual([element.tagName, element.className, element.getAttribute('src'), element.alt, element.hidden], ['img', 'kh-logo', 'kj.png', '', false]);

    element.dispatch('error');
    assert.deepEqual([element.hidden, refreshed], [true, 1], 'a broken image is nothing to show; the layout is asked to look again');

    draw({ imageUrl: 'kj.png' });
    assert.equal(element.hidden, false, 'the same picture sent again gets another chance');
    assert.equal(draw(null), false);
    assert.equal(draw({ imageUrl: '' }), false);
});

test('hostLogo_AndVenueLogo_AreTwoComponents_EachWithItsOwnElement', () => {
    const screen = loadScreen();
    const dom = createFakeDom();
    const venue = screen.screenComponent('venue-logo');
    const host = screen.screenComponent('host-logo');

    assert.notEqual(venue, host);
    const venueImage = venue.create(dom.doc, {});
    const hostImage = host.create(dom.doc, {});
    venue.update(venueImage, { imageUrl: 'venue.png' });
    host.update(hostImage, { imageUrl: 'kj.png' });

    assert.deepEqual([venueImage.getAttribute('src'), hostImage.getAttribute('src')], ['venue.png', 'kj.png']);
    hostImage.dispatch('error');
    assert.deepEqual([venueImage.hidden, hostImage.hidden], [false, true], 'one failing picture leaves the other up');
});

test('lyricProgress_Component_DrawsTheHostsProgressIntoTheElementTheLayoutGives', () => {
    const dom = createFakeDom();
    const words = dom.element();
    const { element, draw, registration } = component('lyric-progress', { clock: () => 10, wordsLayer: words, requestFrame: () => 1 });

    assert.equal(element.className, 'kh-progress');
    assert.equal(draw({ mode: 'bars', lastWordSeconds: 150, durationSeconds: 200, lanes: [{ color: '#0080ff', spans: [{ start: 1, end: 5 }] }] }), true);
    assert.deepEqual(element.children.map((c) => c.className), ['kh-progress__bars']);
    assert.deepEqual(words.children.map((c) => c.className), ['kh-progress__outro'], 'the outro box goes in the words\' area');
    assert.equal(element.dataset.bars, 'bottom');

    registration.placed(element, { row: 'top', size: 'large', state: 'on', outer: 'marquee', inner: 'words' });
    assert.deepEqual([element.dataset.bars, element.dataset.besideMarquee], ['top', 'true']);

    assert.equal(draw(null), false);
    assert.equal(element.dataset.bars, undefined);
});

test('indexHtml_PlainMarquee_LeavesRoomForDescenders_WithoutGrowingTheBand', () => {
    // The text sits on a line exactly its font size tall, inside a viewport that clips: with no room
    // of its own, the tails of g, j, p, q and y were cut off. The room is given back by an equal
    // negative margin, so the band stays the height the layout sizes it from the font size.
    const html = require('node:fs').readFileSync(require('node:path').join(__dirname, '..', 'screen-ui', 'index.html'), 'utf8');
    const selector = '.kh-marquee:not([data-pinned="true"]) .kh-marquee__viewport';
    const at = html.indexOf(`${selector} {`);
    assert.ok(at >= 0, `${selector} has a rule`);
    const rule = html.slice(at, html.indexOf('}', at));

    const room = rule.match(/padding-block:\s*([\d.]+)em/);
    const giveBack = rule.match(/margin-block:\s*-([\d.]+)em/);
    assert.ok(room, 'the viewport has room above and below the line');
    assert.ok(Number(room[1]) >= 0.25, 'enough for a descender (about 0.21em in the system font)');
    assert.ok(giveBack && giveBack[1] === room[1], 'and gives it all back, so the band keeps its height');
});

