'use strict';

// A page for the screen chrome (screen-chrome.js): its three elements, a stand-in visualizer and the
// real chrome built over them. Shared by the chrome's test files.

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

function chromePage({ stillSrc = null, visualizer = {}, elementAudioSource = () => null, releaseElementTap = () => {}, systemAudio = null } = {}) {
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
    // Getters kept, so a test can hand in a visualizer whose state moves.
    const fakeVisualizer = Object.defineProperties({
        active: false,
        setLook() {},
        freeze() {},
        setAudio() {},
        show(look) { shown.push(plain(look)); return Promise.resolve(visualizer.showResult ?? true); },
        hide() { calls.push('hide'); },
    }, Object.getOwnPropertyDescriptors(visualizer));
    const background = fakeElement('audio');

    const chrome = screen.createScreenChrome({
        doc,
        overlay: { setColors: (c) => colors.push(plain(c)) },
        visualizer: fakeVisualizer,
        background,
        loadVisualizerLevels: () => {},
        elementAudioSource,
        releaseElementTap,
        onNextSingerCard: (up) => cards.push(up),
        systemAudio,
    });

    return { chrome, elements, root, colors, shown, calls, cards, background, visualizer: fakeVisualizer };
}

module.exports = { fakeElement, chromePage };
