'use strict';

// The console's Esc in shortcuts.js (KHost.UserInterface), which this harness can load because it
// is a plain script with no imports: a fake document, its keydown listeners, and the one dialog.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const shortcutsPath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'wwwroot', 'js', 'shortcuts.js');

class FakeElement {
    constructor(name, { parent = null, log = [], doc = null } = {}) {
        this.name = name;
        this.parent = parent;
        this.log = log;
        this.doc = doc;
        this.isContentEditable = false;
        this.tagName = 'DIV';
    }

    closest(selector) {
        for (let e = this; e; e = e.parent) if (e.matches(selector)) return e;
        return null;
    }

    matches(selector) {
        return selector.split(',').some((part) => part.trim() === this.name);
    }

    contains(other) {
        for (let e = other; e; e = e.parent) if (e === this) return true;
        return false;
    }

    click() { this.log.push(`click ${this.name}`); }

    // A text box the host typed in tells the page on blur: change first, then focus leaves.
    blur() {
        if (this.doc.activeElement !== this) return;
        if (this.pending) this.log.push(`change ${this.name}`);
        this.pending = false;
        this.doc.activeElement = this.doc.body;
    }
}

/// One dialog holding a text box and its Esc target, with shortcuts.js listening on the document.
function consoleWithADialog() {
    const log = [];
    const listeners = new Map();
    const doc = {
        addEventListener(type, fn) { if (!listeners.has(type)) listeners.set(type, []); listeners.get(type).push(fn); },
        querySelector: () => null,
        querySelectorAll: (selector) => (selector === '.kh-dialog [data-kh-escape]' ? [escape] : []),
    };
    doc.body = new FakeElement('body', { log, doc });
    const dialog = new FakeElement('.kh-dialog', { parent: doc.body, log, doc });
    const escape = new FakeElement('[data-kh-escape]', { parent: dialog, log, doc });
    const box = new FakeElement('input', { parent: dialog, log, doc });
    box.tagName = 'INPUT';
    doc.activeElement = doc.body;

    vm.runInNewContext(fs.readFileSync(shortcutsPath, 'utf8'), {
        document: doc, window: {}, Element: FakeElement, HTMLElement: FakeElement,
    });

    const press = (target) => {
        const event = {
            key: 'Escape', target, defaultPrevented: false,
            ctrlKey: false, metaKey: false, altKey: false, shiftKey: false,
            preventDefault() { this.defaultPrevented = true; },
        };
        for (const fn of listeners.get('keydown') || []) fn(event);
    };

    return { doc, dialog, box, log, press };
}

test('Escape_WhileTypingInADialog_SendsTheTextBeforeClosing', () => {
    const { doc, box, log, press } = consoleWithADialog();
    doc.activeElement = box;
    box.pending = true;

    press(box);

    assert.deepEqual(log, ['change input', 'click [data-kh-escape]']);
});

test('Escape_WithNothingFocusedInTheDialog_ClicksTheTargetOnly', () => {
    const { doc, log, press } = consoleWithADialog();

    press(doc.body);

    assert.deepEqual(log, ['click [data-kh-escape]']);
});

test('Escape_InAnOpenMenu_IsLeftToTheMenu', () => {
    const { doc, dialog, log, press } = consoleWithADialog();
    const combo = new FakeElement('[aria-expanded="true"]', { parent: dialog, log, doc });
    const input = new FakeElement('input', { parent: combo, log, doc });
    doc.activeElement = input;
    input.pending = true;

    press(input);

    assert.deepEqual(log, []);
});
