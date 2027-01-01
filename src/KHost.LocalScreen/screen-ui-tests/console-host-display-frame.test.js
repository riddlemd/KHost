'use strict';

// The console's half of the host display (KHost.UserInterface/wwwroot/js/host-display-frame.js): it tells
// the square's page whether the console can see it (the window's visibility, the frame on screen), to
// the frame's own origin only. The module's exports are read by running its source with the `export`
// keywords taken off, in a vm context over a fake window and document.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const plain = (value) => JSON.parse(JSON.stringify(value));

const modulePath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'wwwroot', 'js', 'host-display-frame.js');

function load() {
    const docListeners = new Map();
    const observers = [];
    class IntersectionObserver {
        constructor(callback) { this.callback = callback; this.targets = []; this.disconnected = false; observers.push(this); }
        observe(target) { this.targets.push(target); }
        disconnect() { this.disconnected = true; }
        report(isIntersecting) { this.callback([{ isIntersecting }]); }
    }
    const document = {
        visibilityState: 'visible',
        addEventListener(type, fn) { docListeners.set(fn, type); },
        removeEventListener(type, fn) { docListeners.delete(fn); },
        setVisibility(state) { this.visibilityState = state; for (const [fn, type] of [...docListeners]) if (type === 'visibilitychange') fn(); },
    };
    const window = { location: { href: 'app://localhost/' } };
    const source = fs.readFileSync(modulePath, 'utf8').replace(/^export /gm, '');
    const exports = vm.runInNewContext(`${source}\n({ attach, detach })`,
        { window, document, IntersectionObserver, WeakMap, URL },
        { filename: modulePath });
    return { ...exports, document, observers, docListeners };
}

function frame() {
    const posts = [];
    const listeners = new Map();
    return {
        src: 'http://localhost:5251/host-display',
        contentWindow: { postMessage: (data, targetOrigin) => posts.push({ data, targetOrigin }) },
        addEventListener(type, fn) { listeners.set(type, fn); },
        removeEventListener(type) { listeners.delete(type); },
        load() { listeners.get('load')?.(); },
        posts,
        listeners,
    };
}

test('attach_ConsoleHidden_TellsThePageToRest_AtItsOwnOriginOnly', () => {
    const m = load();
    const f = frame();
    m.attach(f);

    m.document.setVisibility('hidden');
    m.document.setVisibility('visible');

    assert.deepEqual(plain(f.posts), [
        { data: { khostHostDisplay: 'view', visible: false }, targetOrigin: 'http://localhost:5251' },
        { data: { khostHostDisplay: 'view', visible: true }, targetOrigin: 'http://localhost:5251' },
    ]);
});

test('attach_FrameOffScreen_TellsThePageToRest', () => {
    const m = load();
    const f = frame();
    m.attach(f);
    const [observer] = m.observers;
    assert.equal(observer.targets[0], f);

    observer.report(false);
    assert.deepEqual(plain(f.posts.at(-1).data), { khostHostDisplay: 'view', visible: false });

    observer.report(true);
    assert.deepEqual(plain(f.posts.at(-1).data), { khostHostDisplay: 'view', visible: true });
});

test('attach_APageThatLoadsAgain_IsToldAgain', () => {
    const m = load();
    const f = frame();
    m.attach(f);
    m.observers[0].report(false);
    f.posts.length = 0;

    f.load();
    assert.deepEqual(plain(f.posts), [{ data: { khostHostDisplay: 'view', visible: false }, targetOrigin: 'http://localhost:5251' }]);
});

test('detach_StopsWatching', () => {
    const m = load();
    const f = frame();
    m.attach(f);
    m.detach(f);

    assert.equal(m.observers[0].disconnected, true);
    assert.equal(m.docListeners.size, 0);
    m.document.setVisibility('hidden');
    assert.deepEqual(f.posts, []);
});
