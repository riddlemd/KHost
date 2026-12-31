// KHost page kit: the script a plugin's page loads from /plugins/_kit/page-kit.js. It gives the page
// `window.khost`:
//   khost.api(path, init)   fetch() on the page's own API (/plugins/{id}/pages/{key}/api/{path}) with the page's
//                           token; init.json sends a value as JSON. Never another origin, never a redirect.
//   khost.json(path, init)  the same, read as JSON; throws on a status outside 2xx.
//   khost.resize(height?)   tells the dialog how tall the page is (done by itself whenever the page changes size).
//   khost.setTitle(title)   the dialog's title (and the tab's).
//   khost.close()           closes the dialog (or the tab, where the browser allows it).
//   khost.inDialog          whether the page is in the console's dialog rather than a tab of its own.
// The page's look follows the console's theme as it changes: told by the dialog, or found by asking for the
// stylesheet again in a tab. Versioned with the plugin contracts: calls are only ever added.
(function (root) {
    'use strict';

    const doc = root.document;
    const FROM_PAGE = 'plugin-page';
    const TO_PAGE = 'plugin-page-host';
    const KIT_STYLESHEET = '/plugins/_kit/page-kit.css';
    const TOKEN_HEADER = 'X-KHost-Page-Token';
    const THEME_POLL_MS = 15000;
    const MAX_TITLE_LENGTH = 200;

    const meta = (name) => doc.querySelector(`meta[name="${name}"]`)?.getAttribute('content') ?? null;

    // The dialog's frame shares the console's origin; a page framed by anything else is treated as a tab.
    const parentWindow = root.parent && root.parent !== root ? root.parent : null;
    const inDialog = (() => {
        if (!parentWindow) return false;
        try { return parentWindow.location.origin === root.location.origin; } catch { return false; }
    })();

    function post(type, fields) {
        if (!inDialog) return false;
        parentWindow.postMessage({ khost: FROM_PAGE, type, ...fields }, root.location.origin);
        return true;
    }

    /// The page's API address for `path`, refusing anything that would leave it: the token goes only there.
    function apiUrl(path) {
        const base = meta('khost-page-api');
        if (!base) throw new Error('khost.api: this page was not opened through KHost.');
        if (typeof path !== 'string') throw new TypeError('khost.api: the path must be a string.');
        if (/^[a-z][a-z0-9+.-]*:/i.test(path) || path.startsWith('//') || path.includes('\\')) {
            throw new TypeError('khost.api: the path must be relative to the page\'s API.');
        }

        const relative = path.replace(/^\/+/, '');
        if (relative.split(/[?#]/)[0].split('/').some((segment) => segment === '..' || segment === '.' || /^%2e/i.test(segment))) {
            throw new TypeError('khost.api: the path may not climb out of the page\'s API.');
        }

        const apiRoot = new URL(base, root.location.href);
        const url = new URL(relative, apiRoot);
        if (url.origin !== root.location.origin || !url.pathname.startsWith(apiRoot.pathname)) {
            throw new TypeError('khost.api: the path must stay inside the page\'s API.');
        }
        return url.href;
    }

    function api(path, init) {
        const options = { ...(init || {}) };
        const token = meta('khost-page-token');
        const url = apiUrl(path);
        if (!token) return Promise.reject(new Error('khost.api: this page has no token; open it again from KHost.'));

        const headers = new root.Headers(options.headers || {});
        headers.set(TOKEN_HEADER, token);
        if (options.json !== undefined) {
            headers.set('Content-Type', 'application/json');
            options.body = JSON.stringify(options.json);
            if (!options.method) options.method = 'POST';
        }
        delete options.json;

        return root.fetch(url, {
            ...options,
            headers,
            mode: 'same-origin',
            credentials: 'same-origin',
            redirect: 'error',
        });
    }

    async function json(path, init) {
        const response = await api(path, init);
        if (!response.ok) {
            const error = new Error(`khost.json: ${path} answered ${response.status}.`);
            error.status = response.status;
            throw error;
        }
        return response.status === 204 ? null : response.json();
    }

    // The page's own height: the root element's box, which (unlike scrollHeight) shrinks with the content.
    let lastHeight = -1;
    let resizePending = false;

    function measure() {
        const box = doc.documentElement.getBoundingClientRect();
        return Math.ceil(box.height);
    }

    function resize(height) {
        const value = height === undefined ? measure() : Number(height);
        if (!Number.isFinite(value) || value <= 0 || value === lastHeight) return;
        lastHeight = value;
        post('resize', { height: value });
    }

    function scheduleResize() {
        if (resizePending) return;
        resizePending = true;
        root.requestAnimationFrame(() => {
            resizePending = false;
            resize();
        });
    }

    function setTitle(title) {
        const text = String(title ?? '').trim().slice(0, MAX_TITLE_LENGTH);
        if (text) doc.title = text;
        post('title', { title: text });
    }

    function close() {
        if (!post('close')) root.close();
    }

    // Swaps the kit stylesheet for a fresh copy: the console's theme changed.
    function kitLinks() {
        return [...doc.querySelectorAll('link[rel~="stylesheet"]')].filter((link) => {
            try { return new URL(link.getAttribute('href'), root.location.href).pathname === KIT_STYLESHEET; } catch { return false; }
        });
    }

    function reloadTheme(version) {
        for (const link of kitLinks()) {
            const url = new URL(link.getAttribute('href'), root.location.href);
            url.searchParams.set('v', String(version ?? Date.now()));
            link.setAttribute('href', url.pathname + url.search);
        }
    }

    // In the dialog the console says when; only its own window, on its own origin, in its shape.
    root.addEventListener('message', (event) => {
        if (!inDialog || event.source !== parentWindow || event.origin !== root.location.origin) return;
        const data = event.data;
        if (!data || typeof data !== 'object' || data.khost !== TO_PAGE) return;
        if (data.type === 'theme') reloadTheme();
    });

    // In a tab nobody says, so the stylesheet's ETag is asked after now and then.
    let themeTag = null;
    async function checkTheme() {
        try {
            const response = await root.fetch(KIT_STYLESHEET, { cache: 'no-store', credentials: 'same-origin', mode: 'same-origin' });
            const tag = response.headers.get('ETag');
            if (!tag) return;
            if (themeTag !== null && tag !== themeTag) reloadTheme(tag.replace(/[^a-z0-9]/gi, ''));
            themeTag = tag;
        } catch {
            // The host is restarting or gone; the next check tries again.
        }
    }

    function start() {
        if (inDialog) {
            if (doc.title) post('title', { title: doc.title.trim().slice(0, MAX_TITLE_LENGTH) });
            if (typeof root.ResizeObserver === 'function') new root.ResizeObserver(scheduleResize).observe(doc.documentElement);
            resize();
        } else if (kitLinks().length > 0) {
            checkTheme();
            root.setInterval(checkTheme, THEME_POLL_MS);
            doc.addEventListener('visibilitychange', () => { if (doc.visibilityState === 'visible') checkTheme(); });
        }
    }

    root.khost = Object.freeze({ api, json, resize, setTitle, close, inDialog, reloadTheme });

    if (doc.readyState === 'loading') doc.addEventListener('DOMContentLoaded', start, { once: true });
    else start();
})(window);
