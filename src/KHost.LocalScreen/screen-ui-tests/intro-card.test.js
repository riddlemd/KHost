'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { loadScreen } = require('./load-screen.js');
const { createFakeDom } = require('./fake-dom.js');

/// An intro card on a fake page, its animation frames held for the test to run, a clock that can be
/// told to throw once, and console.error caught.
function introCard() {
    const screen = loadScreen();
    const dom = createFakeDom();
    const frames = [];
    const errors = [];
    screen.document = dom.doc;
    screen.requestAnimationFrame = (f) => { frames.push(f); return frames.length; };
    screen.console = { ...console, error: (...args) => errors.push(args.join(' ')) };
    let t = 0;
    let throwsNext = 0;
    const layer = dom.element();
    const card = screen.createIntroCard(layer, () => {
        if (throwsNext > 0) { throwsNext--; throw new Error('one bad frame'); }
        return t;
    });
    return {
        card, frames, errors, el: layer.children[0],
        setClock(at) { t = at; },
        throwNext(times = 1) { throwsNext = times; },
        runFrame: () => frames.shift()(),
    };
}

const timing = { pages: [{ showFromSeconds: 5 }] };

test('createIntroCard_TakesItselfDownAtTheFirstPage', () => {
    const { card, el, setClock, runFrame } = introCard();
    card.set({ title: 'First song' }, timing);
    assert.equal(el.hidden, false);

    setClock(30);
    runFrame();
    assert.equal(el.hidden, true);
});

/// A throw used to leave a stale frame id behind, so no later set() started the loop again and every
/// later song's card stayed up over its words.
test('createIntroCard_AFrameThatThrows_KeepsTheLoopGoingAndSaysSoOnce', () => {
    const { card, frames, errors, el, setClock, throwNext, runFrame } = introCard();
    card.set({ title: 'First song' }, timing);
    throwNext(2);
    runFrame();
    runFrame();
    assert.equal(frames.length, 1, 'the next frame is still asked for');
    assert.equal(errors.length, 1, 'logged once, not every frame');
    assert.match(errors[0], /one bad frame/);

    setClock(30);                          // well past the first page of words
    runFrame();
    assert.equal(el.hidden, true, 'the card still goes');

    setClock(0);
    card.set({ title: 'Next song' }, timing);
    setClock(30);
    runFrame();
    assert.equal(el.hidden, true, 'the next song\'s card goes too');
});
