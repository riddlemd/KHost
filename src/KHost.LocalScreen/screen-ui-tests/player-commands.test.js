'use strict';

// The page's command router (player.js handleCommand): which commands take the "Up next" card down.
// player.js wires the whole page at its top level, so this lifts handleCommand's own source out of it
// and runs it against the real screen chrome, with stand-ins for the transport handlers.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadScreen } = require('./load-screen.js');
const { createFakeDom } = require('./fake-dom.js');

function handleCommandSource() {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const match = player.match(/^function handleCommand\(raw\) \{[\s\S]*?^\}/m);
    if (!match) throw new Error('handleCommand not found in player.js');
    return match[0];
}

function page() {
    const screen = loadScreen();
    const dom = createFakeDom();
    dom.withId('still', 'img');
    dom.withId('placeholder');
    const nextSinger = dom.withId('nextSinger');
    nextSinger.hidden = true;
    nextSinger.appendChild(Object.assign(dom.element('span'), { className: 'kh-next__singer' }));
    nextSinger.appendChild(Object.assign(dom.element('span'), { className: 'kh-next__song' }));

    const transport = [];
    screen.screenChrome = screen.createScreenChrome({
        doc: dom.doc,
        overlay: { setColors() {} },
        visualiser: { active: false, setLook() {}, freeze() {}, setAudio() {}, show: () => Promise.resolve(true), hide() {} },
        background: dom.element('audio'),
        loadVisualiserLevels() {},
        elementAudioSource: () => null,
        releaseElementTap() {},
    });
    vm.runInContext(`
        var commandHandlers = {
            'load': (m) => transport.push('load'),
            // The real onPlay hands the song the screen the same way.
            'play': (m) => { transport.push('play'); screenChrome.songDrawing(); },
            'pause': (m) => transport.push('pause'),
            'seek': (m) => transport.push('seek'),
            'next-singer': screenChrome.showNextSinger,
            'hide-next-singer': screenChrome.clearNextSinger,
        };
        ${handleCommandSource()}
    `, Object.assign(screen, { transport }));

    const send = (message) => screen.handleCommand(JSON.stringify(message));
    return { send, nextSinger, transport };
}

// Host: song playing -> Pause -> Announce Next Singer -> Resume. The program never moved, so the host
// keeps the card up and sends no hide-next-singer; the page must agree.
test('handleCommand_ResumeAfterAnnouncingWhilePaused_LeavesTheCardUp', () => {
    const { send, nextSinger, transport } = page();
    send({ type: 'load', url: 'song.m3u8' });
    send({ type: 'play' });
    send({ type: 'pause' });
    send({ type: 'next-singer', singer: 'Ana', song: 'Song', background: 'over' });

    send({ type: 'play' });

    assert.equal(nextSinger.hidden, false);
    assert.deepEqual(transport, ['load', 'play', 'pause', 'play']);
});

// Host: card up over a playing song (announced in the outro) -> key change. The host reopens the same
// program and says so: 'load' with reload, then 'play'.
test('handleCommand_KeyChangeReloadOfTheSameSong_LeavesTheCardUp', () => {
    const { send, nextSinger } = page();
    send({ type: 'load', url: 'song.m3u8' });
    send({ type: 'play' });
    send({ type: 'next-singer', singer: 'Ana', song: 'Song', background: 'over' });

    send({ type: 'load', url: 'song-plus-one.m3u8', songOffsetSeconds: 120, reload: true });
    send({ type: 'play' });

    assert.equal(nextSinger.hidden, false);
});

// A new song starting is somebody taking the screen back: the card stays through its load and goes
// when it plays, so nothing shows between the card and the song.
test('handleCommand_ANewSongLoads_KeepsTheCardUntilItPlays', () => {
    const { send, nextSinger } = page();
    send({ type: 'next-singer', singer: 'Ana', song: 'Song', background: 'over' });

    send({ type: 'load', url: 'next.m3u8' });
    assert.equal(nextSinger.hidden, false);

    send({ type: 'play' });
    assert.equal(nextSinger.hidden, true);
});

// A seek or a pause leaves the card alone.
test('handleCommand_PauseAndSeek_LeaveTheCardUp', () => {
    const { send, nextSinger } = page();
    send({ type: 'next-singer', singer: 'Ana', background: 'over' });
    send({ type: 'pause' });
    send({ type: 'seek', position: 30 });
    assert.equal(nextSinger.hidden, false);
});
