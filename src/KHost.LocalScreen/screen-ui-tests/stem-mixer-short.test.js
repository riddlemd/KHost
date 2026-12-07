'use strict';

// The stem mixer playing a short version: the song's kept pieces back to back, crossfaded at each
// seam, on one audio clock (Beta: short mode). A fake AudioContext records every source started
// and every gain curve, so the tests read the schedule the room would hear.

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen } = require('./load-screen.js');

class FakeParam {
    constructor(value) {
        this.value = value;
        this.calls = [];
    }

    cancelScheduledValues(at) { this.calls.push(['cancel', at]); }
    setValueAtTime(value, at) { this.calls.push(['set', value, at]); }
    linearRampToValueAtTime(value, at) { this.calls.push(['ramp', value, at]); }
    setValueCurveAtTime(curve, at, duration) { this.calls.push(['curve', curve[0] < curve[curve.length - 1] ? 'in' : 'out', at, duration]); }
}

/// A page whose stems are already decoded (as after a wake), so play() schedules at once.
function shortPage(pieces, { length = 100, now = 10 } = {}) {
    const screen = loadScreen();
    const sources = [];
    const gains = [];

    class FakeAudioContext {
        constructor() {
            this.state = 'running';
            this.currentTime = now;
            this.destination = {};
        }

        createGain() {
            const gain = { gain: new FakeParam(1), connect() {}, disconnect() {} };
            gains.push(gain);
            return gain;
        }

        createBufferSource() {
            const source = {
                started: null, stops: [], gain: null,
                connect(node) { this.gain = node; },
                disconnect() {},
                start(when, offset) { this.started = { when, offset }; },
                stop(when) { this.stops.push(when); },
            };
            sources.push(source);
            return source;
        }

        resume() { return Promise.resolve(); }
        close() { this.state = 'closed'; return Promise.resolve(); }
        decodeAudioData() { return new Promise(() => {}); }
    }

    screen.AudioContext = FakeAudioContext;
    screen.AbortController = AbortController;
    screen.fetch = () => new Promise(() => {});

    const stems = [{ role: 'Music', url: 'music.ogg', volume: 100 }];
    const buffers = [{ duration: length }];
    const mixer = screen.createStemMixer(stems, 0, () => {}, 1, buffers, pieces);
    const context = mixer.analysisSource().context;
    return { screen, sources, gains, mixer, context, lead: screen.$('START_LEAD_SECONDS'), fade: screen.$('SHORT_CROSSFADE_SECONDS') };
}

// A 100 s song starting at 10 s and jumping 40 → 60: 70 s long.
const PIECES = [{ from: 10, to: 40 }, { from: 60, to: 100 }];
const started = (page) => page.sources.filter((s) => s.started).map((s) => [s.started.when, s.started.offset]);

test('createStemMixer_WithPieces_IsTheShortLength', () => {
    const page = shortPage(PIECES);

    assert.equal(page.mixer.duration, 70);
    assert.equal(page.mixer.currentTime, 0);
});

test('play_WithPieces_SchedulesEachPieceBackToBack', async () => {
    const page = shortPage(PIECES);

    await page.mixer.play();

    const when = 10 + page.lead;
    assert.deepEqual(started(page), [[when, 10], [when + 30, 60]]);
});

test('play_WithPieces_CrossfadesAtTheSeam', async () => {
    const page = shortPage(PIECES);

    await page.mixer.play();

    const seam = 10 + page.lead + 30;
    const [first, second] = page.sources;
    assert.deepEqual(first.gain.gain.calls.filter((c) => c[0] === 'curve'), [['curve', 'out', seam, page.fade]]);
    assert.deepEqual(first.stops, [seam + page.fade], 'the outgoing piece stops once faded');
    assert.deepEqual(second.gain.gain.calls.filter((c) => c[0] === 'curve'), [['curve', 'in', seam, page.fade]]);
    assert.deepEqual(second.stops, [], 'the last piece runs to its end');
});

test('play_FromTheTop_FadesTheTrimmedIntroIn', async () => {
    const page = shortPage(PIECES);
    const edge = () => page.screen.$('SHORT_INTRO_FADE_SECONDS');

    await page.mixer.play();

    // Made in order: the master, then the start-and-stop edge.
    const when = 10 + page.lead;
    assert.ok(page.gains[1].gain.calls.some((c) => c[0] === 'ramp' && c[1] === 1 && Math.abs(c[2] - (when + edge())) < 1e-9),
        'the intro comes up over half a second, not the click-guard edge');
});

test('currentTime_SetWithPieces_LandsInThePieceThatPlaysThen', async () => {
    const page = shortPage(PIECES);
    await page.mixer.play();
    page.sources.length = 0;

    page.mixer.currentTime = 35;   // short 35 = song 65

    assert.deepEqual(started(page), [[10 + page.lead, 65]]);
    assert.equal(page.mixer.currentTime, 35);
});

test('currentTime_WithPieces_RunsOnTheShortClock', async () => {
    const page = shortPage(PIECES);
    await page.mixer.play();

    page.context.currentTime = 10 + page.lead + 32;

    assert.equal(page.mixer.currentTime, 32, 'two seconds past the seam');
});

test('ended_WithPieces_IsTheEndOfTheShortVersion', async () => {
    const page = shortPage(PIECES);
    await page.mixer.play();

    page.context.currentTime = 10 + page.lead + 69;
    assert.equal(page.mixer.ended, false);

    page.context.currentTime = 10 + page.lead + 70;
    assert.equal(page.mixer.ended, true);
});

test('retime_TurningAComingCutOff_KeepsWhatIsPlayingAndDropsTheJump', async () => {
    const page = shortPage(PIECES);
    await page.mixer.play();
    page.context.currentTime = 10 + page.lead + 5;   // short 5 = song 15
    const [playing, upcoming] = page.sources;

    assert.equal(page.mixer.retime([{ from: 10, to: 100 }]), true);

    assert.deepEqual(upcoming.stops.at(-1) <= page.context.currentTime, true, 'the landing piece never sounds');
    assert.ok(playing.stops.at(-1) >= 10 + page.lead + 5 + 85, 'the piece playing now runs on to the end');
    assert.equal(page.sources.filter((s) => s !== playing && s !== upcoming && s.started).length, 0, 'nothing restarted');
    assert.equal(page.mixer.currentTime, 5, 'the same moment of the song, the same short time here');
    assert.equal(page.mixer.duration, 90);
});

test('retime_TurningTheIntroBackOn_MovesTheShortClockButNotTheSound', async () => {
    const page = shortPage(PIECES);
    await page.mixer.play();
    page.context.currentTime = 10 + page.lead + 5;   // song 15

    page.mixer.retime([{ from: 0, to: 40 }, { from: 60, to: 100 }]);

    assert.equal(page.mixer.currentTime, 15, 'song 15 is short 15 once the intro plays');
    assert.equal(page.mixer.duration, 80);
});

test('retime_TurningACutOn_SchedulesTheJumpAhead', async () => {
    const page = shortPage([{ from: 10, to: 100 }]);
    await page.mixer.play();
    const now = 10 + page.lead + 5;               // song 15
    page.context.currentTime = now;
    const [playing] = page.sources;

    page.mixer.retime(PIECES);

    const seam = now + 25;                          // song 40 is 25 s on
    const landing = page.sources.find((s) => s !== playing && s.started);
    assert.deepEqual([landing.started.when, landing.started.offset], [seam, 60]);
    assert.equal(playing.stops.at(-1), seam + page.fade);
    assert.deepEqual(playing.gain.gain.calls.filter((c) => c[0] === 'curve').at(-1), ['curve', 'out', seam, page.fade]);
});

// The host greys a cut out only from its own clock, so a click in the last moment before a cut can
// reach the page once it is already inside it. Two cuts: 40 -> 60 and 80 -> 90, switched on at song 45.
test('retime_ACutSwitchedOnWhenThePageIsInsideIt_JumpsToItsSeamAsASeekDoes', async () => {
    const page = shortPage([{ from: 10, to: 100 }]);
    await page.mixer.play();
    const now = 10 + page.lead + 35;             // short 35 = song 45, past the cut's start (40)
    page.context.currentTime = now;
    const [playing] = page.sources;
    const edge = page.screen.$('EDGE_FADE_SECONDS');

    page.mixer.retime([{ from: 10, to: 40 }, { from: 60, to: 80 }, { from: 90, to: 100 }]);

    assert.ok(playing.stops.at(-1) <= now + edge, 'the cut stops sounding at once');
    const restarted = page.sources.filter((s) => s !== playing && s.started).map((s) => [s.started.when, s.started.offset]);
    assert.deepEqual(restarted, [[now + page.lead, 60], [now + page.lead + 20, 90]], 'the seam, then the next piece after it');
    assert.equal(page.mixer.currentTime, 30, 'the seam, in short time');
    assert.equal(page.mixer.duration, 60);
});

test('retime_TheOnlyCutSwitchedOnWhenThePageIsInsideIt_JumpsToItsSeam', async () => {
    const page = shortPage([{ from: 10, to: 100 }]);
    await page.mixer.play();
    const now = 10 + page.lead + 35;             // song 45
    page.context.currentTime = now;
    const [playing] = page.sources;

    page.mixer.retime(PIECES);

    assert.ok(playing.stops.at(-1) <= now + page.screen.$('EDGE_FADE_SECONDS'), 'the cut is not played through');
    assert.deepEqual(started(page).filter(([when]) => when > 10 + page.lead), [[now + page.lead, 60]]);
    assert.equal(page.mixer.currentTime, 30);
    assert.equal(page.mixer.duration, 70);
});

test('retime_Paused_MovesTheMark', () => {
    const page = shortPage(PIECES);
    page.mixer.currentTime = 5;    // song 15

    page.mixer.retime([{ from: 0, to: 100 }]);

    assert.equal(page.mixer.currentTime, 15);
});

test('retime_WithoutPieces_DoesNothing', () => {
    const page = shortPage(null);

    assert.equal(page.mixer.retime(PIECES), false);
    assert.equal(page.mixer.duration, 100);
});

test('snapshot_CarriesThePieces', () => {
    const page = shortPage(PIECES);

    // Made inside the page, so compared as plain data: the two realms' objects never share a prototype.
    assert.deepEqual(JSON.parse(JSON.stringify(page.mixer.snapshot().pieces)), PIECES);
});
