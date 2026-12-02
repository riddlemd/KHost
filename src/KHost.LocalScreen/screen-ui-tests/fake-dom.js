// Just enough of a DOM for the screen page's components, layout and preview host: elements whose
// children know their parent, data attributes, styles that keep custom properties, listeners, a
// settable box for measuring, and a count of every move, so a test can tell a pass that changed
// nothing from one that rebuilt the page. Built here rather than pulled in: the tests take no
// dependencies.

'use strict';

function createFakeDom() {
    const moves = { count: 0 };
    const byId = new Map();

    function matches(el, selector) {
        return selector.split(',').map((s) => s.trim()).some((one) => {
            if (one.startsWith('.')) return (el.className || '').split(/\s+/).includes(one.slice(1));
            const attr = one.match(/^\[data-([a-z-]+)\]$/);
            if (attr) {
                const name = attr[1].replace(/-([a-z])/g, (_, c) => c.toUpperCase());
                return el.dataset && name in el.dataset;
            }
            return (el.tagName || '').toLowerCase() === one.toLowerCase();
        });
    }

    function element(tag = 'div') {
        const properties = new Map();
        const el = {
            tagName: tag,
            parentNode: null,
            children: [],
            dataset: {},
            hidden: false,
            className: '',
            textContent: '',
            attributes: {},
            listeners: {},
            clientWidth: 0,
            scrollWidth: 0,
            offsetWidth: 0,
            width: 0,
            height: 0,
            rect: null,
            style: {
                properties,
                animation: '',
                setProperty(name, value) { properties.set(name, String(value)); },
                removeProperty(name) { properties.delete(name); },
                getPropertyValue(name) { return properties.get(name) ?? ''; },
            },
            set id(value) { byId.set(value, el); el.attributes.id = value; },
            get id() { return el.attributes.id ?? ''; },
            addEventListener(type, fn) { (el.listeners[type] ||= []).push(fn); },
            dispatch(type, event = {}) { for (const fn of el.listeners[type] || []) fn(event); },
            appendChild(child) { return el.insertBefore(child, null); },
            insertBefore(child, before) {
                moves.count++;
                if (child.parentNode) child.parentNode.removeChild(child);
                child.parentNode = el;
                const at = before ? el.children.indexOf(before) : -1;
                if (at < 0) el.children.push(child);
                else el.children.splice(at, 0, child);
                return child;
            },
            removeChild(child) {
                moves.count++;
                const at = el.children.indexOf(child);
                if (at >= 0) el.children.splice(at, 1);
                child.parentNode = null;
                return child;
            },
            replaceChildren(...children) {
                for (const child of el.children) child.parentNode = null;
                el.children = [];
                for (const child of children) el.appendChild(child);
            },
            get firstElementChild() { return el.children[0] ?? null; },
            get childElementCount() { return el.children.length; },
            getBoundingClientRect() {
                const r = el.rect || { left: 0, top: 0, width: 0, height: 0 };
                return { ...r, right: r.left + r.width, bottom: r.top + r.height };
            },
            getAttribute(name) { return el.attributes[name] ?? null; },
            setAttribute(name, value) { el.attributes[name] = String(value); },
            removeAttribute(name) { delete el.attributes[name]; },
            closest(selector) {
                for (let at = el; at; at = at.parentNode) if (matches(at, selector)) return at;
                return null;
            },
            querySelector(selector) { return find(el, (c) => matches(c, selector)); },
            cloneNode(deep) {
                const copy = element(el.tagName);
                copy.className = el.className;
                copy.textContent = el.textContent;
                copy.dataset = { ...el.dataset };
                if (deep) for (const child of el.children) copy.appendChild(child.cloneNode(true));
                return copy;
            },
            getContext() {
                const fills = (el.fills ||= []);
                return new Proxy({}, {
                    get(target, key) {
                        if (key in target) return target[key];
                        if (key === 'measureText') return (text) => ({ width: String(text).length * 10 });
                        if (key === 'fill') return () => fills.push(target.fillStyle);
                        // A stamped off-page canvas carries what was filled on it.
                        if (key === 'drawImage') return (source) => { if (source && source.fills) fills.push(...source.fills); };
                        return () => {};
                    },
                    set(target, key, value) { target[key] = value; return true; },
                });
            },
        };
        return el;
    }

    function find(root, match) {
        for (const child of root.children || []) {
            if (match(child)) return child;
            const deeper = find(child, match);
            if (deeper) return deeper;
        }
        return null;
    }

    const listeners = {};
    const doc = {
        documentElement: element('html'),
        head: element('head'),
        createElement: (tag) => element(tag),
        createTextNode: (value) => Object.assign(element('#text'), { textContent: value }),
        getElementById: (id) => byId.get(id) ?? null,
        addEventListener(type, fn) { (listeners[type] ||= []).push(fn); },
        dispatch(type, event = {}) { for (const fn of listeners[type] || []) fn(event); },
    };

    /// An element the page's markup would have, found by id.
    function withId(id, tag = 'div') {
        const el = element(tag);
        el.id = id;
        return el;
    }

    return { doc, element, withId, moves };
}

/// Every text in a subtree, '|'-joined, leaves only.
function text(el) {
    return el.children && el.children.length ? el.children.map(text).join('|') : el.textContent;
}

module.exports = { createFakeDom, text };
