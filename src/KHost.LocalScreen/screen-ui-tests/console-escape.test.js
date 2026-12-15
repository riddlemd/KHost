'use strict';

// The console's Esc in shortcuts.js (KHost.UserInterface), which this harness can load because it
// is a plain script with no imports: a fake document, its keydown listeners, a dialog and the
// open DropdownMenus (their overlay is the [data-kh-menu-escape] target).

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const shortcutsPath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'wwwroot', 'js', 'shortcuts.js');

class FakeElement {
    // `also` lists the other selectors it answers to (a trigger is both a class and aria-expanded).
    constructor(name, { parent = null, log = [], doc = null, also = [] } = {}) {
        this.name = name;
        this.selectors = [name, ...also];
        this.parent = parent;
        this.log = log;
        this.doc = doc;
        this.isContentEditable = false;
        this.tagName = 'DIV';
        if (doc && doc.all) doc.all.push(this);
    }

    closest(selector) {
        for (let e = this; e; e = e.parent) if (e.matches(selector)) return e;
        return null;
    }

    matches(selector) {
        return selector.split(',').some((part) => this.selectors.includes(part.trim()));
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

/// A console with shortcuts.js listening on the document; `withDialog` adds one dialog holding a text
/// box and its Esc target. Elements are kept in the order made, which stands for page order.
function console_({ withDialog = true } = {}) {
    const log = [];
    const listeners = new Map();
    const doc = {
        all: [],
        addEventListener(type, fn) { if (!listeners.has(type)) listeners.set(type, []); listeners.get(type).push(fn); },
        querySelector: () => null,
        // A plain selector, or one descendant pair (".kh-dialog [data-kh-escape]").
        querySelectorAll(selector) {
            const [outer, inner] = selector.includes(' ') ? selector.split(' ') : [null, selector];
            return doc.all.filter((e) => e.matches(inner) && (!outer || (e.parent && e.parent.closest(outer))));
        },
    };
    doc.body = new FakeElement('body', { log, doc });
    doc.activeElement = doc.body;

    let dialog = null;
    let box = null;
    if (withDialog) {
        dialog = new FakeElement('.kh-dialog', { parent: doc.body, log, doc });
        new FakeElement('[data-kh-escape]', { parent: dialog, log, doc });
        box = new FakeElement('input', { parent: dialog, log, doc });
        box.tagName = 'INPUT';
    }

    vm.runInNewContext(fs.readFileSync(shortcutsPath, 'utf8'), {
        document: doc, window: {}, Element: FakeElement, HTMLElement: FakeElement,
    });

    let last = null;
    const press = (target) => {
        const event = {
            key: 'Escape', target, defaultPrevented: false,
            ctrlKey: false, metaKey: false, altKey: false, shiftKey: false,
            preventDefault() { this.defaultPrevented = true; },
        };
        for (const fn of listeners.get('keydown') || []) fn(event);
        last = event;
    };

    /// An open DropdownMenu as the component draws it: its trigger (aria-expanded), the overlay
    /// that closes it when clicked, and the menu with one item.
    const openMenu = (parent, label) => {
        const root = new FakeElement('.kh-dropdown', { parent, log, doc });
        const trigger = new FakeElement('.kh-dropdown__trigger', { parent: root, log, doc, also: ['[aria-expanded="true"]'] });
        new FakeElement(`[data-kh-menu-escape] ${label}`, { parent: root, log, doc, also: ['[data-kh-menu-escape]'] });
        const menu = new FakeElement('.kh-dropdown__menu', { parent: root, log, doc });
        const item = new FakeElement('button', { parent: menu, log, doc });
        return { trigger, menu, item };
    };

    return { doc, dialog, box, log, press, openMenu, prevented: () => last.defaultPrevented };
}

function consoleWithADialog() {
    return console_();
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

test('Escape_WithAMenuOpen_ClosesIt', () => {
    const { doc, log, press, openMenu, prevented } = console_({ withDialog: false });
    openMenu(doc.body, 'Menu');

    press(doc.body);

    assert.deepEqual(log, ['click [data-kh-menu-escape] Menu']);
    assert.equal(prevented(), true);
});

// Clicking the trigger leaves focus on it, and it reads aria-expanded="true" while open; that marks a
// menu that shuts on Esc itself (a ComboBox), which a DropdownMenu does not.
test('Escape_OnTheOpenMenusTrigger_ClosesIt', () => {
    const { doc, log, press, openMenu } = console_({ withDialog: false });
    const { trigger } = openMenu(doc.body, 'Menu');
    doc.activeElement = trigger;

    press(trigger);

    assert.deepEqual(log, ['click [data-kh-menu-escape] Menu']);
});

test('Escape_OnAMenuItem_ClosesTheMenu', () => {
    const { doc, log, press, openMenu } = console_({ withDialog: false });
    const { item } = openMenu(doc.body, 'Menu');
    doc.activeElement = item;

    press(item);

    assert.deepEqual(log, ['click [data-kh-menu-escape] Menu']);
});

test('Escape_WithTwoMenusOpen_ClosesTheLastOne', () => {
    const { doc, log, press, openMenu } = console_({ withDialog: false });
    openMenu(doc.body, 'First');
    openMenu(doc.body, 'Second');

    press(doc.body);

    assert.deepEqual(log, ['click [data-kh-menu-escape] Second']);
});

// A SplitButton's menu (Edit Venue's "Save ▾") as the component draws it: the toggle keeps focus
// once clicked and reads aria-expanded="true", and its overlay is the menu's Esc target.
test('Escape_OnAnOpenSplitButtonInADialog_ClosesItsMenuNotTheDialog', () => {
    const { doc, dialog, log, press } = consoleWithADialog();
    const root = new FakeElement('.kh-split-btn', { parent: dialog, log, doc });
    const toggle = new FakeElement('.kh-split-btn__toggle', { parent: root, log, doc, also: ['[aria-expanded="true"]'] });
    new FakeElement('[data-kh-menu-escape] Save', { parent: root, log, doc, also: ['[data-kh-menu-escape]'] });
    doc.activeElement = toggle;

    press(toggle);

    assert.deepEqual(log, ['click [data-kh-menu-escape] Save']);
});

test('Escape_WithNothingOpen_IsLeftAlone', () => {
    const { doc, log, press, prevented } = console_({ withDialog: false });

    press(doc.body);

    assert.deepEqual(log, []);
    assert.equal(prevented(), false);
});

// A menu left open on the console when a dialog came up (a chord opens one over it) waits: the
// dialog is on top.
test('Escape_WithAMenuOpenBehindADialog_ClosesTheDialog', () => {
    const { doc, log, press, openMenu } = console_({ withDialog: false });
    openMenu(doc.body, 'Menu');
    const dialog = new FakeElement('.kh-dialog', { parent: doc.body, log, doc });
    new FakeElement('[data-kh-escape]', { parent: dialog, log, doc });

    press(doc.body);

    assert.deepEqual(log, ['click [data-kh-escape]']);
});

test('Escape_WithAMenuOpenInsideTheDialog_ClosesTheMenuFirst', () => {
    const { doc, dialog, log, press, openMenu } = consoleWithADialog();
    const { item } = openMenu(dialog, 'Menu');
    doc.activeElement = item;

    press(item);

    assert.deepEqual(log, ['click [data-kh-menu-escape] Menu']);
});

test('Escape_InAComboBoxInsideAnOpenMenu_IsLeftToTheComboBox', () => {
    const { doc, log, press, openMenu } = console_({ withDialog: false });
    const { menu } = openMenu(doc.body, 'Menu');
    const combo = new FakeElement('[aria-expanded="true"]', { parent: menu, log, doc });
    const input = new FakeElement('input', { parent: combo, log, doc });

    press(input);

    assert.deepEqual(log, []);
});
