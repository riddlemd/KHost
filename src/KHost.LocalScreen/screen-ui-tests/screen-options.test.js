'use strict';

// The page's parts as properties (screen-options.js), and where player.js honors them: the router it
// builds, whether it says anything back, whether anything can be heard, which parts it builds at all.
// A page with no options block is the room's screen, exactly as before there were options.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadScreen, plain } = require('./load-screen.js');

const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');

/// What ScreenPageOptions.HostDisplay writes into the page (held to the C# by ScreenPageOptionsTests).
const HOST_DISPLAY = {
    visualizer: false, layout: false, introCard: false, stills: false, sound: false, video: true,
    cdgDrawing: true, windowControls: false, reports: false, followPlayhead: true, restWhenHidden: true,
};

/// What ScreenPageOptions.Screen writes: everything on.
const SCREEN = {
    visualizer: true, layout: true, introCard: true, stills: true, sound: true, video: true,
    cdgDrawing: true, windowControls: true, reports: true, followPlayhead: false, restWhenHidden: false,
};

/// Every command player.js routes today, by the keys of its table.
function routedCommands() {
    const table = player.match(/^const commandHandlers = \{([\s\S]*?)^\};/m);
    if (!table) throw new Error('commandHandlers not found in player.js');
    return [...table[1].matchAll(/^\s+'([a-zA-Z-]+)':/gm)].map((m) => m[1]);
}

const screen = loadScreen();

test('read_NoBlock_IsTheRoomsScreen', () => {
    assert.deepEqual(plain(screen.readScreenOptions(undefined)), SCREEN);
    assert.deepEqual(plain(screen.$('screenOptions')), SCREEN, 'a page loaded with no block');
});

test('read_TheScreensBlock_IsEverythingOn', () => {
    assert.deepEqual(plain(screen.readScreenOptions(SCREEN)), SCREEN);
});

test('read_AKeyLeftOutOrMisspelled_KeepsTheRoomsValue', () => {
    const options = screen.readScreenOptions({ visualizer: 'no', layout: 0, stills: false });
    assert.equal(options.visualizer, true);
    assert.equal(options.layout, true);
    assert.equal(options.stills, false);
});

test('read_AFollowerBlockAskingForSoundOrReports_GetsNeither', () => {
    const options = screen.readScreenOptions({ ...HOST_DISPLAY, sound: true, reports: true });
    assert.equal(options.sound, false);
    assert.equal(options.reports, false);
});

test('read_IsFrozen', () => {
    const options = screen.readScreenOptions(HOST_DISPLAY);
    assert.throws(() => { 'use strict'; options.sound = true; });
});

test('ignored_TheScreen_DropsNothing', () => {
    assert.deepEqual(plain(screen.screenOptionsIgnoredCommands(screen.readScreenOptions(SCREEN))), []);

    const handlers = Object.fromEntries(routedCommands().map((type) => [type, () => {}]));
    const before = Object.keys(handlers);
    screen.applyScreenOptions(handlers, screen.readScreenOptions(undefined));
    assert.deepEqual(Object.keys(handlers), before);
});

test('ignored_TheHostDisplay_KeepsOnlyWhatTheSongIsDrawnFrom', () => {
    const handlers = Object.fromEntries(routedCommands().map((type) => [type, () => {}]));
    screen.applyScreenOptions(handlers, screen.readScreenOptions(HOST_DISPLAY));

    assert.deepEqual(Object.keys(handlers).sort(), [
        'hostLost', 'load', 'pause', 'play', 'screen-theme', 'seek', 'stop', 'timed-lyrics',
    ]);
});

test('ignored_WithoutSound_NoAudioCommandIsTaken', () => {
    const ignored = screen.screenOptionsIgnoredCommands(screen.readScreenOptions({ sound: false }));
    for (const type of ['volume', 'song-volume', 'stem-volume', 'short-pieces', 'bg-load', 'bg-play', 'bg-volume', 'bg-mute', 'system-audio', 'system-audio-chunk']) {
        assert.ok(ignored.includes(type), type);
    }
});

test('ignored_EveryNameIsOneThePageRoutes', () => {
    const routed = routedCommands();
    const everythingOff = screen.readScreenOptions(Object.fromEntries(Object.keys(SCREEN).map((k) => [k, false])));
    for (const type of screen.screenOptionsIgnoredCommands(everythingOff)) assert.ok(routed.includes(type), `${type} is not routed by player.js`);
});

test('silence_WithoutSound_MutesEveryElementForGood', () => {
    const elements = [{ muted: false }, { muted: false }];
    screen.silenceMediaElements(screen.readScreenOptions(HOST_DISPLAY), elements);
    assert.deepEqual(plain(elements), [{ muted: true, defaultMuted: true }, { muted: true, defaultMuted: true }]);
});

test('silence_TheScreen_TouchesNothing', () => {
    const elements = [{ muted: false, hidden: false }];
    screen.silenceMediaElements(screen.readScreenOptions(SCREEN), elements);
    assert.deepEqual(plain(elements), [{ muted: false, hidden: false }]);
});

test('inert_StandIns_AnswerWhatThePageAsksOfTheRealOnes', async () => {
    const visualizer = screen.createInertVisualizer();
    assert.equal(visualizer.active, false);
    assert.equal(visualizer.video, null);
    assert.equal(await visualizer.show({}), false);
    for (const method of ['setAudio', 'setLevels', 'setLook', 'hide', 'freeze', 'resize']) assert.equal(typeof visualizer[method], 'function', method);

    assert.equal(typeof screen.createInertIntroCard().set, 'function');
    const cdg = screen.createInertCdgPicture();
    assert.equal(await cdg.show('u'), false);
    assert.equal(cdg.active, false);
});

// ── player.js ────────────────────────────────────────────────────────

function lifted(name) {
    const match = player.match(new RegExp(`^function ${name}\\([\\s\\S]*?^\\}`, 'm'));
    if (!match) throw new Error(`${name} not found in player.js`);
    return match[0];
}

/// player.js's send, with the page's options and a bridge that records.
function sendWith(block) {
    const sent = [];
    const context = vm.createContext({
        window: { khostScreen: { send: (raw) => sent.push(JSON.parse(raw)) } },
        screenOptions: screen.readScreenOptions(block),
        JSON,
    });
    vm.runInContext(lifted('send'), context);
    return { send: context.send, sent };
}

test('send_TheScreen_ReportsToItsHost', () => {
    const { send, sent } = sendWith(SCREEN);
    send({ type: 'state', position: 3 });
    send({ type: 'ended', position: 180 });
    assert.deepEqual(plain(sent).map((m) => m.type), ['state', 'ended']);
});

test('send_TheHostDisplay_SaysNothingToAnything', () => {
    const { send, sent } = sendWith(HOST_DISPLAY);
    for (const type of ['ready', 'state', 'ended', 'bg-ended', 'error', 'toggle-fullscreen', 'wake']) send({ type });
    assert.deepEqual(sent, []);
});

test('router_TheHostDisplay_HoldsEachSongInAFollower', () => {
    const block = player.match(/^\/\/ The host display holds each song[\s\S]*?^applyScreenOptions\(commandHandlers, screenOptions\);$/m);
    assert.ok(block, 'the host display wiring not found in player.js');

    const run = (options) => {
        const words = [];
        const context = vm.createContext({
            commandHandlers: Object.fromEntries(routedCommands().map((type) => [type, `room ${type}`])),
            screenOptions: screen.readScreenOptions(options),
            applyScreenOptions: screen.applyScreenOptions,
            onFollowedLoad: 'followed load',
            onTimedLyrics: () => {},
            hostDisplay: { words: (lyrics) => words.push(lyrics) },
        });
        vm.runInContext(block[0], context);
        return { handlers: context.commandHandlers, words };
    };

    const host = run(HOST_DISPLAY);
    assert.equal(host.handlers['load'], 'followed load');
    host.handlers['timed-lyrics']({ lyrics: { pages: [] } });
    assert.equal(host.words.length, 1, 'the display hears whether the song has words');
    assert.equal(host.handlers['visualizer'], undefined);

    const room = run(SCREEN);
    assert.equal(room.handlers['load'], 'room load');
    assert.equal(room.handlers['timed-lyrics'], 'room timed-lyrics');
    assert.equal(room.handlers['visualizer'], 'room visualizer');
});
