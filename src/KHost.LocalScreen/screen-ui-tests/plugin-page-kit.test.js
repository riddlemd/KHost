'use strict';

// The page kit plugins' pages load (KHost.UserInterface/PageKit/page-kit.js): khost.api only ever sends the
// page's token to the page's own API, the dialog is told the page's size, title and close only when the page is
// in the console's own frame, and a theme switch reaches the page from its parent alone, or by the stylesheet's
// ETag in a tab. Loaded into a vm context over a fake window and document.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

// Objects made inside the vm context have its prototypes; compared as plain data.
const plain = (value) => JSON.parse(JSON.stringify(value));

const kitPath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'PageKit', 'page-kit.js');
const source = fs.readFileSync(kitPath, 'utf8');

const ORIGIN = 'http://localhost:5251';
const PAGE = `${ORIGIN}/plugins/abc/pages/counter/index.html`;
const API = '/plugins/abc/pages/counter/api/';
const TOKEN = 'T'.repeat(43);

/// A page with the kit loaded: `frame` is 'dialog' (the console's own frame), 'foreign' (framed by another
/// origin) or 'tab'.
function page({ frame = 'dialog', token = TOKEN, api = API, title = 'Sample counter', height = 300, kitLink = true, fetchReply } = {}) {
    const posts = [];
    const fetches = [];
    const intervals = [];
    const listeners = new Map();
    const docListeners = new Map();
    const observers = [];
    let closed = 0;

    const metas = { 'khost-page-token': token, 'khost-page-api': api };
    const links = kitLink ? [link('/plugins/_kit/page-kit.css'), link('app.css')] : [link('app.css')];

    const doc = {
        readyState: 'complete',
        title,
        visibilityState: 'visible',
        documentElement: { getBoundingClientRect: () => ({ height }) },
        querySelector(selector) {
            const m = /^meta\[name="([^"]+)"\]$/.exec(selector);
            if (!m || metas[m[1]] == null) return null;
            return { getAttribute: (name) => (name === 'content' ? metas[m[1]] : null) };
        },
        querySelectorAll(selector) {
            assert.equal(selector, 'link[rel~="stylesheet"]');
            return links;
        },
        addEventListener(type, fn) { docListeners.set(type, fn); },
    };

    const parent = {
        postMessage(data, targetOrigin) { posts.push({ data, targetOrigin }); },
        get location() {
            if (frame === 'foreign') throw new Error('SecurityError: cross-origin');
            return { origin: ORIGIN };
        },
    };

    const window = {
        document: doc,
        location: { href: PAGE, origin: ORIGIN },
        Headers,
        fetch(url, init) {
            fetches.push({ url, init });
            return Promise.resolve(fetchReply ? fetchReply(url, init) : { ok: true, status: 200, headers: new Headers(), json: async () => ({}) });
        },
        requestAnimationFrame(fn) { fn(); },
        setInterval(fn, ms) { intervals.push({ fn, ms }); return intervals.length; },
        ResizeObserver: class { constructor(fn) { this.fn = fn; observers.push(this); } observe(target) { this.target = target; } },
        addEventListener(type, fn) { listeners.set(type, fn); },
        close() { closed++; },
    };
    window.parent = frame === 'tab' ? window : parent;

    vm.runInNewContext(source, { window, URL, Headers, JSON, Promise, Error, TypeError, String, Number }, { filename: kitPath });

    return {
        khost: window.khost, window, parent, posts, fetches, intervals, observers, links, docListeners,
        get closed() { return closed; },
        message: (event) => listeners.get('message')(event),
        setHeight(value) { height = value; },
    };
}

function link(href) {
    const attributes = { href, rel: 'stylesheet' };
    return { getAttribute: (name) => attributes[name], setAttribute: (name, value) => { attributes[name] = value; } };
}

test('khost.api sends the token to the page\'s own API, same-origin only and never following a redirect', async () => {
    const { khost, fetches } = page();

    await khost.api('count');

    assert.equal(fetches.length, 1);
    assert.equal(fetches[0].url, `${ORIGIN}${API}count`);
    assert.equal(fetches[0].init.headers.get('X-KHost-Page-Token'), TOKEN);
    assert.equal(fetches[0].init.mode, 'same-origin');
    assert.equal(fetches[0].init.credentials, 'same-origin');
    assert.equal(fetches[0].init.redirect, 'error');
});

test('khost.api keeps a query and a leading slash inside the API', async () => {
    const { khost, fetches } = page();

    await khost.api('/songs/42?sort=name');

    assert.equal(fetches[0].url, `${ORIGIN}${API}songs/42?sort=name`);
});

test('khost.api with json sends it as a JSON POST, keeping the page\'s own headers', async () => {
    const { khost, fetches } = page();

    await khost.api('count', { json: { by: 2 }, headers: { 'X-Mine': '1' } });

    const { init } = fetches[0];
    assert.equal(init.method, 'POST');
    assert.equal(init.body, '{"by":2}');
    assert.equal(init.headers.get('Content-Type'), 'application/json');
    assert.equal(init.headers.get('X-Mine'), '1');
    assert.equal(init.headers.get('X-KHost-Page-Token'), TOKEN);
    assert.equal('json' in init, false);
});

test('khost.api refuses any path that would carry the token anywhere but the page\'s API', () => {
    const { khost, fetches } = page();

    for (const bad of [
        'https://evil.example/steal',
        'http://localhost:5251/plugins/other/pages/x/api/y',
        '//evil.example/steal',
        'javascript:alert(1)',
        'data:text/plain,x',
        '\\\\evil.example\\steal',
        '..\\steal',
        '../index.html',
        'songs/../../index.html',
        './count',
        '%2e%2e/index.html',
        '%2E%2e/index.html',
    ]) {
        assert.throws(() => khost.api(bad), TypeError, bad);
    }
    assert.throws(() => khost.api(42), TypeError);
    assert.equal(fetches.length, 0);
});

test('khost.api on a page KHost did not open says so and sends nothing', async () => {
    const noToken = page({ token: null });
    await assert.rejects(noToken.khost.api('count'), /no token/);
    assert.equal(noToken.fetches.length, 0);

    const noApi = page({ api: null });
    assert.throws(() => noApi.khost.api('count'), /not opened through KHost/);
});

test('khost.json reads the answer, and throws with the status on a failure', async () => {
    const { khost } = page({
        fetchReply: (url) => url.endsWith('/count')
            ? { ok: true, status: 200, json: async () => ({ count: 3 }) }
            : { ok: false, status: 500, json: async () => ({}) },
    });

    assert.deepEqual(await khost.json('count'), { count: 3 });
    await assert.rejects(khost.json('fail'), (error) => error.status === 500);
});

test('in the console\'s frame the page posts its title and height to the console\'s origin, never to "*"', () => {
    const { posts, observers, khost } = page({ height: 312.4 });

    assert.equal(khost.inDialog, true);
    assert.deepEqual(plain(posts.map((p) => p.data)), [
        { khost: 'plugin-page', type: 'title', title: 'Sample counter' },
        { khost: 'plugin-page', type: 'resize', height: 313 },
    ]);
    assert.ok(posts.every((p) => p.targetOrigin === ORIGIN));
    assert.equal(observers.length, 1);
});

test('the page re-posts its height when it changes size, and only when it changed', () => {
    const p = page({ height: 300 });
    p.posts.length = 0;

    p.observers[0].fn();
    p.setHeight(480);
    p.observers[0].fn();
    p.observers[0].fn();

    assert.deepEqual(p.posts.map((x) => x.data.height), [480]);
});

test('setTitle and close tell the dialog', () => {
    const p = page();
    p.posts.length = 0;

    p.khost.setTitle('  Offline songs (12)  ' + 'x'.repeat(300));
    p.khost.close();

    assert.equal(p.posts[0].data.type, 'title');
    assert.equal(p.posts[0].data.title.length, 200);
    assert.ok(p.posts[0].data.title.startsWith('Offline songs (12)'));
    assert.deepEqual(plain(p.posts[1].data), { khost: 'plugin-page', type: 'close' });
    assert.equal(p.closed, 0);
});

test('a page framed by another origin talks to nobody: it is treated as a tab', () => {
    const p = page({ frame: 'foreign' });

    p.khost.resize(500);
    p.khost.setTitle('x');
    p.khost.close();

    assert.equal(p.khost.inDialog, false);
    assert.equal(p.posts.length, 0);
    assert.equal(p.closed, 1);
});

test('in a tab nothing is posted and close closes the tab', () => {
    const p = page({ frame: 'tab' });

    p.khost.close();

    assert.equal(p.khost.inDialog, false);
    assert.equal(p.posts.length, 0);
    assert.equal(p.closed, 1);
});

test('the console\'s theme message reloads the kit stylesheet and leaves the page\'s own alone', () => {
    const p = page();

    p.message({ source: p.parent, origin: ORIGIN, data: { khost: 'plugin-page-host', type: 'theme' } });

    assert.match(p.links[0].getAttribute('href'), /^\/plugins\/_kit\/page-kit\.css\?v=\d+$/);
    assert.equal(p.links[1].getAttribute('href'), 'app.css');
});

test('a theme message from anyone but the console, or of another shape, changes nothing', () => {
    const p = page();
    const other = {};

    p.message({ source: other, origin: ORIGIN, data: { khost: 'plugin-page-host', type: 'theme' } });
    p.message({ source: p.parent, origin: 'https://evil.example', data: { khost: 'plugin-page-host', type: 'theme' } });
    p.message({ source: p.parent, origin: ORIGIN, data: { khost: 'plugin-page', type: 'theme' } });
    p.message({ source: p.parent, origin: ORIGIN, data: 'theme' });
    p.message({ source: p.parent, origin: ORIGIN, data: null });

    assert.equal(p.links[0].getAttribute('href'), '/plugins/_kit/page-kit.css');
});

test('in a tab the kit asks for the stylesheet\'s ETag now and then, and reloads it when it moved', async () => {
    let tag = '"aaa"';
    const p = page({ frame: 'tab', fetchReply: () => ({ ok: true, status: 200, headers: new Headers({ ETag: tag }) }) });

    assert.equal(p.intervals.length, 1);
    assert.equal(p.intervals[0].ms, 15000);
    await new Promise((resolve) => setImmediate(resolve));
    assert.equal(p.links[0].getAttribute('href'), '/plugins/_kit/page-kit.css');

    tag = '"bbb"';
    await p.intervals[0].fn();

    assert.equal(p.links[0].getAttribute('href'), '/plugins/_kit/page-kit.css?v=bbb');
    assert.ok(p.fetches.every((f) => f.url === '/plugins/_kit/page-kit.css' && f.init.headers === undefined));
});

test('the theme check never carries the token', async () => {
    const p = page({ frame: 'tab', fetchReply: () => ({ ok: true, status: 200, headers: new Headers({ ETag: '"a"' }) }) });
    await new Promise((resolve) => setImmediate(resolve));

    assert.ok(p.fetches.length > 0);
    assert.ok(p.fetches.every((f) => !JSON.stringify(f.init).includes(TOKEN)));
});
