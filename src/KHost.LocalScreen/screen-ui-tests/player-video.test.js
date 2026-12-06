'use strict';

// The listeners player.js puts on the song's two video elements. player.js wires the whole page at its
// top level, so this lifts the videos.forEach block out of it and runs it on fake elements.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadScreen } = require('./load-screen.js');
const { createFakeDom } = require('./fake-dom.js');

function videoListenersSource() {
    const player = fs.readFileSync(path.join(__dirname, '..', 'screen-ui', 'player.js'), 'utf8');
    const match = player.match(/^videos\.forEach\(\(v\) => \{[\s\S]*?^\}\);/m);
    if (!match) throw new Error('videos.forEach not found in player.js');
    return match[0];
}

function chrome() {
    const screen = loadScreen();
    const dom = createFakeDom();
    dom.withId('still', 'img');
    const placeholder = dom.withId('placeholder');
    const nextSinger = dom.withId('nextSinger');
    nextSinger.hidden = true;
    nextSinger.appendChild(Object.assign(dom.element('span'), { className: 'kh-next__singer' }));
    nextSinger.appendChild(Object.assign(dom.element('span'), { className: 'kh-next__song' }));
    const c = screen.createScreenChrome({
        doc: dom.doc,
        overlay: { setColours() {} },
        visualiser: { active: false, setLook() {}, freeze() {}, setAudio() {}, show: () => Promise.resolve(true), hide() {} },
        background: dom.element('audio'),
        loadVisualiserLevels() {},
        elementAudioSource: () => null,
        releaseElementTap() {},
    });
    return { screen, dom, chrome: c, placeholder };
}

// A venue with no picture: its placeholder is the idle screen, and the chrome keeps it up through a
// song's load until the song plays (songDrawing), as it keeps a venue's picture. A video's first frame
// decoding while the song waits for Play must not take it down behind the chrome's back.
test('videoListeners_FirstFrameLoadsBeforePlay_LeaveThePlaceholderUp', () => {
    const { screen, dom, chrome: c, placeholder } = chrome();
    c.hideStill({});
    c.hideStill({ forSong: true });

    const video = dom.element('video');
    vm.runInContext(videoListenersSource(), Object.assign(screen, {
        videos: [video],
        placeholder,
        current: { el: video },
        stemMixer: null,
        retapVisualiser() {},
        send() {},
        reportError() {},
    }));
    video.dispatch('loadeddata');

    assert.equal(placeholder.hidden, false);

    c.songDrawing();
    assert.equal(placeholder.hidden, true, 'the song has the screen once it plays');
});
