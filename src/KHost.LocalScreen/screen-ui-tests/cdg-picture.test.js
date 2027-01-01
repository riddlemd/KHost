'use strict';

// The screen's own CD+G picture (cdg-picture.js): its decoder held to ffmpeg's (the decoder every encoded
// CD+G goes through, recorded by record-cdg-goldens.js), the keying rules of issue 25, the clock it
// draws on, and the picture's mounting on a canvas. The discs are synthetic (cdg-discs.js).

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadScreen } = require('./load-screen.js');
const discs = require('./cdg-discs.js');
const { describe: describePicture } = require('./record-cdg-goldens.js');
const goldens = require('./golden/cdg-ffmpeg.json');

const screen = loadScreen();
const allCases = discs.makeAllCases();
const scrolls = discs.makeScrolls();
const { ALLCASES } = discs;

const W = 300;
const H = 216;

function inBorder(x, y) {
    return x < 6 || x >= W - 6 || y < 12 || y >= H - 12;
}

/// The keyed frame at `t` beside the picture's own indexes there, from one decoder.
function frameWithIndexes(bytes, t, options) {
    const decoder = screen.createCdgDecoder(bytes, options);
    const rgba = Uint8ClampedArray.from(decoder.frameAt(t));
    const raw = decoder.snapshot(decoder.frameIndex(t) * 10 + 10);
    return { decoder, rgba, ...raw };
}

/// Alpha per pixel, grouped by the index under it.
function alphaByIndex({ rgba, index }, where = () => true) {
    const groups = new Map();
    for (let y = 0; y < H; y++) {
        for (let x = 0; x < W; x++) {
            if (!where(x, y)) continue;
            const i = y * W + x;
            const list = groups.get(index[i]) || [];
            list.push(rgba[i * 4 + 3]);
            groups.set(index[i], list);
        }
    }
    return groups;
}

function all(list, predicate) {
    return list.length > 0 && list.every(predicate);
}

// --- against ffmpeg ---

for (const [name, bytes] of [['allcases', allCases], ['scrolls', scrolls]]) {
    for (const [moment, want] of Object.entries(goldens.discs[name])) {
        test(`decoder_DrawsWhatFfmpegDraws_${name}_at_${moment}s`, () => {
            const snap = screen.createCdgDecoder(bytes).snapshot(want.packets);
            const got = describePicture(snap.index, snap.palette);

            assert.deepEqual(got.counts, want.counts, 'pixels per palette index');
            assert.equal(got.sha256, want.sha256, 'every pixel');
            assert.deepEqual(got.colors, want.colors, 'the palette, alpha included');
        });
    }
}

test('goldens_CoverEveryInstructionTheDecoderDraws', () => {
    // Moments after the scroll, the fine offsets, the plain tiles, the palette change, the border and
    // Define Transparent Color, so a decoder that skips one of them fails a golden above.
    const moments = Object.keys(goldens.discs.scrolls).map(Number);
    for (const at of [2.5, 3.5, 4.5, 5.5, 6.5, 7.5, 8.5, 9.5, 10.5, 12.5]) assert.ok(moments.includes(at), `no golden at ${at}s`);
    const transparent = goldens.discs.scrolls['12.5'].colors;
    assert.equal(transparent[1].slice(6), '7f', 'index 1 made half see-through');
});

// --- the keying rules ---

test('frameAt_KeysTheFillIndex_AndOnlyIt', () => {
    const frame = frameWithIndexes(allCases, 20);
    assert.equal(frame.fill, 0);

    const groups = alphaByIndex(frame);
    assert.ok(all(groups.get(0), (a) => a === 0), 'the fill is see-through');
    for (const [index, alphas] of groups) {
        if (index !== 0) assert.ok(all(alphas, (a) => a === 255), `index ${index} stays`);
    }
});

test('frameAt_WordsInAnotherIndexWithTheFillsColor_Stay', () => {
    const frame = frameWithIndexes(allCases, 20);
    const rgb = (i) => [...frame.palette.subarray(i * 4, i * 4 + 3)].join();
    assert.equal(rgb(11), rgb(0), 'the disc drew them in the fill\'s color');

    const sameColor = alphaByIndex(frame).get(11);
    assert.ok(all(sameColor, (a) => a === 255), 'keyed by index, not by color');
});

test('frameAt_ABoxBehindTheWords_Stays', () => {
    const frame = frameWithIndexes(allCases, 20);
    const b = ALLCASES.box;
    const box = alphaByIndex(frame, (x, y) => x >= b.x0 && x <= b.x1 && y >= b.y0 && y <= b.y1);
    assert.ok(all(box.get(10), (a) => a === 255));
    assert.equal(box.get(0), undefined, 'nothing of the box is see-through');
});

test('frameAt_FollowsTheFillWhenTheDiscChangesIt', () => {
    const frame = frameWithIndexes(allCases, ALLCASES.fillChangeAt + 9);
    assert.equal(frame.fill, 12);

    const groups = alphaByIndex(frame);
    assert.ok(all(groups.get(12), (a) => a === 0), 'the new fill is see-through');
    assert.ok(all(groups.get(13), (a) => a === 255), 'its same-colored words stay');
    assert.ok(all(groups.get(1), (a) => a === 255), 'the words stay');
});

test('frameAt_KeysTheBordersIndexInTheBorderOnly', () => {
    // Fill 0, border 5, and a tile of 5 inside the inner area.
    const p = (instruction, data) => {
        const out = new Uint8Array(24);
        out[0] = 0x09; out[1] = instruction;
        data.forEach((b, i) => { out[4 + i] = b; });
        return out;
    };
    const packets = [
        p(30, [0x01, 0x26, 0x3c, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x3c, 0x3c, 0x00, 0x00, 0x00, 0x00]),
        p(31, []),
        p(1, [0, 0]),
        p(2, [5, 0]),
        p(6, [5, 5, 8, 25, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
    ];
    const bytes = new Uint8Array(packets.length * 24 + 24 * 300);
    packets.forEach((pk, i) => bytes.set(pk, i * 24));

    const frame = frameWithIndexes(bytes, 0.5);
    assert.equal(frame.border, 5);
    const border = alphaByIndex(frame, inBorder).get(5);
    const inner = alphaByIndex(frame, (x, y) => !inBorder(x, y)).get(5);
    assert.ok(all(border, (a) => a === 0), 'the border is see-through');
    assert.ok(all(inner, (a) => a === 255), 'the same index inside the picture stays');
    assert.equal(inner.length, 72, 'one whole tile');
});

test('frameAt_ATitleCard_ShowsWholeFromItsFirstTile', () => {
    // A few tile rows in: the card is still mostly fill, but its page gets under half within the look-ahead.
    for (const t of [ALLCASES.titleCardFrom + 0.05, 1.05, ALLCASES.titleCardDrawnBy + 1, ALLCASES.versesFrom - 0.1]) {
        const { rgba } = frameWithIndexes(allCases, t);
        for (let i = 3; i < rgba.length; i += 4) assert.equal(rgba[i], 255, `whole at ${t}s`);
    }
});

test('frameAt_AfterATitleCard_FadesToTheVenueOnceTheFillIsBack', () => {
    const decoder = screen.createCdgDecoder(allCases);
    const at = (t) => decoder.discPicture(decoder.frameIndex(t));

    assert.equal(at(ALLCASES.versesFrom - 0.05), 1);
    const midway = at(ALLCASES.versesFrom + 0.15);
    assert.ok(midway > 0 && midway < 1, `fading, ${midway}`);
    assert.equal(at(ALLCASES.versesFrom + 0.5), 0);
});

test('frameAt_WordsAndABox_AreNotATitleCard', () => {
    // A verse covers about a third of the screen: well under the title-card rule's half.
    const decoder = screen.createCdgDecoder(allCases);
    for (const t of [12, 20, ALLCASES.fillChangeAt + 5, ALLCASES.seconds - 0.1]) {
        const f = decoder.frameIndex(t);
        assert.ok(decoder.coverage(f) > screen.$('CDG_CARD_LEAVE'), `coverage at ${t}s is ${decoder.coverage(f)}`);
        assert.equal(decoder.discPicture(f), 0, `keyed at ${t}s`);
    }
});

test('titleCardRule_LooksAheadOnlyWithinThePage', () => {
    // Words until 3 s, then a new page whose title card starts drawing at 5 s: well inside the look-ahead
    // of the words' last moments, but on another page, so the words stay keyed until their page ends.
    const decoder = screen.createCdgDecoder(discs.makeCardAfterWords(2));
    const at = (t) => decoder.discPicture(decoder.frameIndex(t));

    assert.equal(at(2.9), 0, 'the words\' page');
    assert.equal(at(3.5), 1, 'the card\'s page, whole from before its first tile');
    assert.equal(at(5.05), 1);
});

test('titleCardRule_Thresholds_AreTheSpikes', () => {
    assert.equal(screen.$('CDG_CARD_ENTER'), 0.5);
    assert.equal(screen.$('CDG_CARD_LEAVE'), 0.6);
    assert.equal(screen.$('CDG_CARD_LOOKAHEAD_SECONDS'), 5);
    assert.equal(screen.$('CDG_CARD_FADE_SECONDS'), 0.27);
});

test('frameAt_Unkeyed_DrawsTheDiscWhole', () => {
    const { rgba } = frameWithIndexes(allCases, 20, { keyed: false });
    for (let i = 3; i < rgba.length; i += 4) assert.equal(rgba[i], 255);
});

test('frameAt_AColorTheDiscMadeSeeThrough_GoesOverBlackAsTheStreamDoes', () => {
    const decoder = screen.createCdgDecoder(scrolls, { keyed: false });
    const rgba = decoder.frameAt(12.5);
    const raw = decoder.snapshot(decoder.frameIndex(12.5) * 10 + 10);
    const i = raw.index.indexOf(1);
    assert.ok(i >= 0);
    // White at alpha 127, over black.
    assert.deepEqual([...rgba.subarray(i * 4, i * 4 + 4)], [127, 127, 127, 255]);
});

// --- the clock ---

test('frameAt_BeforeTheSong_DrawsNothing', () => {
    assert.equal(screen.createCdgDecoder(allCases).frameAt(-1.5), null);
});

test('frameAt_TheClockGoingBack_ReplaysTheDiscToThatMoment', () => {
    const decoder = screen.createCdgDecoder(allCases);
    decoder.frameAt(33);
    const back = Uint8ClampedArray.from(decoder.frameAt(13.5));

    const fresh = screen.createCdgDecoder(allCases).frameAt(13.5);
    assert.deepEqual(back, Uint8ClampedArray.from(fresh));
});

test('frameAt_PastTheEnd_HoldsTheLastFrame', () => {
    const decoder = screen.createCdgDecoder(allCases);
    const last = Uint8ClampedArray.from(decoder.frameAt(ALLCASES.seconds - 0.01));
    assert.deepEqual(Uint8ClampedArray.from(decoder.frameAt(ALLCASES.seconds + 60)), last);
});

test('frameAt_ALongDisc_DecodesQuickly', () => {
    // Four minutes: the load's pass and a seek back to the end are what a song pays.
    const long = new Uint8Array(allCases.length * 6);
    for (let k = 0; k < 6; k++) long.set(allCases, k * allCases.length);
    const started = process.hrtime.bigint();
    const decoder = screen.createCdgDecoder(long);
    decoder.frameAt(239);
    decoder.frameAt(1);
    decoder.frameAt(239);
    const ms = Number(process.hrtime.bigint() - started) / 1e6;
    assert.ok(ms < 2000, `${ms} ms`);
});

// --- the picture on a canvas ---

/// A 2D context that records what was drawn.
function recordingContext(log) {
    return {
        imageSmoothingEnabled: true,
        clearRect(...args) { log.push(['clearRect', ...args]); },
        createImageData(w, h) { return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) }; },
        putImageData(image) { log.push(['putImageData', Uint8ClampedArray.from(image.data)]); },
        drawImage(source, x, y, w, h) { log.push(['drawImage', x, y, w, h, this.imageSmoothingEnabled]); },
    };
}

function mount({ clientWidth = 1920, clientHeight = 1080, pixelRatio = 1, bytes = allCases } = {}) {
    const log = [];
    const bufferLog = [];
    const canvas = { hidden: true, width: 0, height: 0, clientWidth, clientHeight, getContext: () => context };
    const context = recordingContext(log);
    const bufferContext = recordingContext(bufferLog);
    const clock = { t: 0 };
    const frames = [];
    const fetches = [];
    const errors = [];
    const picture = screen.createCdgPicture(canvas, {
        clock: () => clock.t,
        fetchBytes: (url) => {
            fetches.push(url);
            if (url.includes('broken')) return Promise.reject(new Error('404'));
            return new Promise((resolve) => setTimeout(() => resolve(bytes.buffer.slice(0)), url.includes('slow') ? 30 : 0));
        },
        requestFrame: (f) => { frames.push(f); return frames.length; },
        createBuffer: () => ({ width: 300, height: 216, getContext: () => bufferContext }),
        pixelRatio: () => pixelRatio,
        reportError: (m) => errors.push(m),
    });
    const draws = () => log.filter((entry) => entry[0] === 'drawImage');
    const lastPut = () => bufferLog.filter((entry) => entry[0] === 'putImageData').at(-1)?.[1];
    return { picture, canvas, clock, frames, fetches, errors, log, draws, lastPut };
}

test('picture_Show_FetchesTheDiscAndDrawsTheClocksFrame', async () => {
    const m = mount();
    m.clock.t = 20;

    assert.equal(await m.picture.show('http://host/media/s1/karaoke.cdg'), true);
    assert.equal(m.canvas.hidden, false);
    assert.deepEqual(m.fetches, ['http://host/media/s1/karaoke.cdg']);

    assert.equal(m.picture.drawNow(), true);
    const expected = screen.createCdgDecoder(allCases).frameAt(20);
    assert.deepEqual(m.lastPut(), Uint8ClampedArray.from(expected));
});

test('picture_ScalesByWholePixels_Unsmoothed', async () => {
    for (const [w, h, ratio, scale] of [[1920, 1080, 1, 5], [1280, 720, 1, 3], [1280, 720, 1.5, 5], [200, 100, 1, 1]]) {
        const m = mount({ clientWidth: w, clientHeight: h, pixelRatio: ratio });
        await m.picture.show('u');
        m.picture.drawNow();

        assert.equal(m.canvas.width, 300 * scale, `${w}x${h}@${ratio}`);
        assert.equal(m.canvas.height, 216 * scale);
        assert.deepEqual(m.draws().at(-1), ['drawImage', 0, 0, 300 * scale, 216 * scale, false]);
    }
});

test('picture_ClockHeldByNothing_KeepsTheLastFrameUp', async () => {
    const m = mount();
    m.clock.t = 20;
    await m.picture.show('u');
    m.picture.drawNow();
    const drawn = m.log.length;

    m.clock.t = null;
    assert.equal(m.picture.drawNow(), false);
    assert.equal(m.log.length, drawn, 'nothing cleared, nothing drawn');
});

test('picture_TheSameFrame_IsNotDrawnAgain', async () => {
    const m = mount();
    m.clock.t = 20;
    await m.picture.show('u');
    m.picture.drawNow();
    m.clock.t = 20.01;
    assert.equal(m.picture.drawNow(), false);
});

test('picture_ASeekBack_DrawsTheFrameThere', async () => {
    const m = mount();
    m.clock.t = 33;
    await m.picture.show('u');
    m.picture.drawNow();

    m.clock.t = 13.5;
    assert.equal(m.picture.drawNow(), true);
    assert.deepEqual(m.lastPut(), Uint8ClampedArray.from(screen.createCdgDecoder(allCases).frameAt(13.5)));
});

test('picture_BeforeTheSong_IsBlank', async () => {
    const m = mount();
    m.clock.t = -2;
    await m.picture.show('u');
    assert.equal(m.picture.drawNow(), true);
    assert.equal(m.log.at(-1)[0], 'clearRect');
    assert.equal(m.draws().length, 0);
});

test('picture_DrawsEveryFrameItIsAskedFor', async () => {
    const m = mount();
    await m.picture.show('u');
    assert.equal(m.frames.length, 1, 'started');
    m.frames.shift()();
    assert.equal(m.frames.length, 1, 'asks for the next');
});

test('picture_Clear_TakesItDownAndStopsDrawing', async () => {
    const m = mount();
    await m.picture.show('u');
    m.picture.clear();

    assert.equal(m.canvas.hidden, true);
    assert.equal(m.picture.active, false);
    assert.equal(m.log.at(-1)[0], 'clearRect');
    m.frames.shift()();
    assert.equal(m.frames.length, 0, 'the loop ended');
});

test('picture_ANewSong_TakesTheLastOneDownAtOnce', async () => {
    const m = mount();
    await m.picture.show('song-1');
    const loading = m.picture.show('slow-song-2');

    assert.equal(m.canvas.hidden, true);
    assert.equal(m.picture.active, false);
    assert.equal(await loading, true);
    assert.equal(m.canvas.hidden, false);
    assert.equal(m.picture.url, 'slow-song-2');
});

test('picture_TheSameSongReopened_KeepsDrawingUntilTheNewCopyIsIn', async () => {
    const m = mount();
    m.clock.t = 20;
    await m.picture.show('song-1');
    const loading = m.picture.show('slow-song-1-plus-one', { keepCurrent: true });

    assert.equal(m.canvas.hidden, false);
    assert.equal(m.picture.url, 'song-1');
    m.clock.t = 21;
    assert.equal(m.picture.drawNow(), true, 'still drawing the old bytes');

    await loading;
    assert.equal(m.picture.url, 'slow-song-1-plus-one');
});

test('picture_AnAnswerOvertakenByANewerShow_IsDropped', async () => {
    const m = mount();
    const first = m.picture.show('slow-a');
    const second = m.picture.show('b');

    assert.equal(await second, true);
    assert.equal(await first, false);
    assert.equal(m.picture.url, 'b');
});

test('picture_TheSameAddressAgain_IsNotFetchedAgain', async () => {
    const m = mount();
    await m.picture.show('a');
    await m.picture.show('a', { keepCurrent: true });
    assert.deepEqual(m.fetches, ['a']);
});

test('picture_AFetchThatFails_IsReportedAndLeavesNothingUp', async () => {
    const m = mount();
    assert.equal(await m.picture.show('broken'), false);
    assert.equal(m.canvas.hidden, true);
    assert.equal(m.errors.length, 1);
    assert.match(m.errors[0], /cdg picture: broken/);
});

test('picture_Resize_FitsTheNextFrameAgain', async () => {
    const m = mount({ clientWidth: 1280, clientHeight: 720 });
    m.clock.t = 20;
    await m.picture.show('u');
    m.picture.drawNow();
    assert.equal(m.canvas.width, 900);

    m.canvas.clientWidth = 1920;
    m.canvas.clientHeight = 1080;
    m.picture.resize();
    assert.equal(m.picture.drawNow(), true);
    assert.equal(m.canvas.width, 1500);
});

test('picture_TouchesNoPageGlobals', () => {
    // Mountable by another page (the host's embedded screen): only what it is handed.
    const source = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'cdg-picture.js'), 'utf8');
    assert.doesNotMatch(source, /document\.|getElementById|window\./);
});

// --- player.js ---

function playerSource(pattern, what) {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const match = player.match(pattern);
    if (!match) throw new Error(`${what} not found in player.js`);
    return match[0];
}

function showSongGraphics() {
    const calls = [];
    const context = vm.createContext({
        cdgPicture: {
            show: (url, options) => calls.push(['show', url, options]),
            clear: () => calls.push(['clear']),
        },
    });
    vm.runInContext(playerSource(/^function showSongGraphics\(message\) \{[\s\S]*?^\}/m, 'showSongGraphics'), context);
    return { run: (message) => context.showSongGraphics(message), calls };
}

test('player_ALoadWithCdgGraphics_DrawsThem', () => {
    const { run, calls } = showSongGraphics();
    run({ type: 'load', url: 's.m3u8', graphics: { kind: 'cdg', url: 'http://h/media/s/karaoke.cdg' } });
    assert.deepEqual(JSON.parse(JSON.stringify(calls)), [['show', 'http://h/media/s/karaoke.cdg', { keepCurrent: false }]]);
});

test('player_AReloadWithCdgGraphics_KeepsThePictureUpMeanwhile', () => {
    const { run, calls } = showSongGraphics();
    run({ type: 'load', url: 's2.m3u8', reload: true, graphics: { kind: 'cdg', url: 'x' } });
    assert.deepEqual(JSON.parse(JSON.stringify(calls)), [['show', 'x', { keepCurrent: true }]]);
});

test('player_ALoadWithoutGraphics_TakesThemDown', () => {
    const { run, calls } = showSongGraphics();
    run({ type: 'load', url: 's.m3u8' });
    run({ type: 'load', url: 's.m3u8', graphics: null });
    run({ type: 'load', url: 's.m3u8', graphics: { kind: 'something-else', url: 'x' } });
    assert.deepEqual(calls, [['clear'], ['clear'], ['clear']]);
});

test('player_ThePicture_FadesWithTheSongAndGoesWithIt', () => {
    const layers = playerSource(/^const songLayers = \[[^\]]*\];/m, 'songLayers');
    assert.match(layers, /cdgCanvas/, 'dimmed by a stop like the words');

    const stop = playerSource(/^async function fadeOutAndStop\(fadeMs\) \{[\s\S]*?^\}/m, 'fadeOutAndStop');
    assert.match(stop, /cdgPicture\.clear\(\)/, 'taken down once the fade is out');

    const load = playerSource(/^function onLoad\(message\) \{[\s\S]*?^\}/m, 'onLoad');
    assert.match(load, /showSongGraphics\(message\)/);
});

test('page_MountsThePictureOverTheVisualizerAndUnderTheWords', () => {
    const html = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'index.html'), 'utf8');
    const at = (needle) => html.indexOf(needle);
    assert.ok(at('id="visualizer-video"') < at('id="cdg-picture"'));
    assert.ok(at('id="cdg-picture"') < at('id="screen-layout"'));
    assert.ok(at('src="cdg-picture.js"') < at('src="player.js"'));
});
