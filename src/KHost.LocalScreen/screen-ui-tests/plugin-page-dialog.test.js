'use strict';

// The console's half of a plugin page dialog (KHost.UserInterface/wwwroot/js/plugin-page-dialog.js): a post is
// taken only from the dialog's own frame window, on the console's origin, in the page kit's shape, with values
// held in range; the theme message goes only to the console's origin. The module's exports are read by running
// its source with the `export` keywords taken off, in a vm context over a fake window.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

// Objects made inside the vm context have its prototypes; compared as plain data.
const plain = (value) => JSON.parse(JSON.stringify(value));

const modulePath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'wwwroot', 'js', 'plugin-page-dialog.js');
const ORIGIN = 'app://localhost';

function load() {
    const listeners = new Set();
    const window = {
        location: { origin: ORIGIN },
        addEventListener(type, fn) { if (type === 'message') listeners.add(fn); },
        removeEventListener(type, fn) { if (type === 'message') listeners.delete(fn); },
    };
    const source = fs.readFileSync(modulePath, 'utf8').replace(/^export /gm, '');
    const exports = vm.runInNewContext(
        `${source}\n({ readPageMessage, attach, notifyTheme, detach, MAX_HEIGHT, MAX_TITLE_LENGTH })`,
        { window, WeakMap, Number, Math },
        { filename: modulePath });
    return { ...exports, window, dispatch: (event) => [...listeners].forEach((fn) => fn(event)), listeners };
}

function frame() {
    const posts = [];
    return { contentWindow: { postMessage: (data, targetOrigin) => posts.push({ data, targetOrigin }) }, posts };
}

const ok = (data, frameWindow) => ({ source: frameWindow, origin: ORIGIN, data: { khost: 'plugin-page', ...data } });

test('readPageMessage takes the kit\'s three messages from the frame on the console\'s origin', () => {
    const { readPageMessage } = load();
    const f = frame().contentWindow;

    assert.deepEqual(plain(readPageMessage(ok({ type: 'resize', height: 300.2 }, f), f, ORIGIN)), { type: 'resize', height: 301 });
    assert.deepEqual(plain(readPageMessage(ok({ type: 'title', title: '  Offline songs  ' }, f), f, ORIGIN)), { type: 'title', title: 'Offline songs' });
    assert.deepEqual(plain(readPageMessage(ok({ type: 'close' }, f), f, ORIGIN)), { type: 'close' });
});

test('readPageMessage drops a post from another window or another origin', () => {
    const { readPageMessage } = load();
    const f = frame().contentWindow;
    const other = frame().contentWindow;

    assert.equal(readPageMessage(ok({ type: 'close' }, other), f, ORIGIN), null);
    assert.equal(readPageMessage({ ...ok({ type: 'close' }, f), origin: 'https://evil.example' }, f, ORIGIN), null);
    assert.equal(readPageMessage({ ...ok({ type: 'close' }, f), origin: 'null' }, f, ORIGIN), null);
    assert.equal(readPageMessage(ok({ type: 'close' }, f), null, ORIGIN), null);
    assert.equal(readPageMessage(ok({ type: 'close' }, f), f, undefined), null);
});

test('readPageMessage drops anything not in the kit\'s shape', () => {
    const { readPageMessage } = load();
    const f = frame().contentWindow;
    const bad = [
        null, 'close', 42, [],
        { type: 'close' },
        { khost: 'plugin-page-host', type: 'close' },
        { khost: 'plugin-page', type: 'navigate', url: 'https://evil.example' },
        { khost: 'plugin-page', type: 'resize', height: '300' },
        { khost: 'plugin-page', type: 'resize', height: NaN },
        { khost: 'plugin-page', type: 'resize', height: Infinity },
        { khost: 'plugin-page', type: 'resize', height: -1 },
        { khost: 'plugin-page', type: 'resize', height: 0 },
        { khost: 'plugin-page', type: 'title', title: 42 },
        { khost: 'plugin-page', type: 'title' },
    ];

    for (const data of bad) assert.equal(readPageMessage({ source: f, origin: ORIGIN, data }, f, ORIGIN), null, JSON.stringify(data));
});

test('readPageMessage holds a height and a title to their bounds', () => {
    const { readPageMessage, MAX_HEIGHT, MAX_TITLE_LENGTH } = load();
    const f = frame().contentWindow;

    assert.equal(readPageMessage(ok({ type: 'resize', height: 1e12 }, f), f, ORIGIN).height, MAX_HEIGHT);
    assert.equal(readPageMessage(ok({ type: 'title', title: 'x'.repeat(5000) }, f), f, ORIGIN).title.length, MAX_TITLE_LENGTH);
});

test('attach hands each accepted post to its .NET method, by the names the caller gave', () => {
    const { attach, dispatch } = load();
    const f = frame();
    const calls = [];
    const dotnet = { invokeMethodAsync: (...args) => { calls.push(args); return Promise.resolve(); } };

    attach(f, dotnet, { resize: 'OnPageResized', title: 'OnPageTitled', close: 'OnPageClosedAsync' });
    dispatch(ok({ type: 'resize', height: 480 }, f.contentWindow));
    dispatch(ok({ type: 'title', title: 'Stats' }, f.contentWindow));
    dispatch(ok({ type: 'close' }, f.contentWindow));
    dispatch(ok({ type: 'close' }, frame().contentWindow));
    dispatch({ source: f.contentWindow, origin: 'https://evil.example', data: { khost: 'plugin-page', type: 'close' } });

    assert.deepEqual(calls, [['OnPageResized', 480], ['OnPageTitled', 'Stats'], ['OnPageClosedAsync']]);
});

test('attach listens once per frame, and detach stops listening', () => {
    const { attach, detach, listeners } = load();
    const f = frame();
    const dotnet = { invokeMethodAsync: () => Promise.resolve() };

    attach(f, dotnet, {});
    attach(f, dotnet, {});
    assert.equal(listeners.size, 1);

    detach(f);
    assert.equal(listeners.size, 0);
});

test('notifyTheme tells the frame, on the console\'s own origin only', () => {
    const { notifyTheme } = load();
    const f = frame();

    notifyTheme(f);
    notifyTheme(null);
    notifyTheme({ contentWindow: null });

    assert.deepEqual(plain(f.posts), [{ data: { khost: 'plugin-page-host', type: 'theme' }, targetOrigin: ORIGIN }]);
});
