'use strict';

// The console's transport chords in shortcuts.js (KHost.UserInterface): Ctrl/Cmd+Enter and friends
// click their button. A held key repeats its keydown, and a repeat must not press the button again.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const shortcutsPath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'wwwroot', 'js', 'shortcuts.js');

class FakeElement {
    constructor(tagName = 'DIV') {
        this.tagName = tagName;
        this.isContentEditable = false;
        this.disabled = false;
        this.clicks = 0;
    }

    closest() { return null; }
    matches() { return false; }
    contains() { return false; }
    click() { this.clicks++; }
}

/// A console with one button per transport chord and shortcuts.js listening on the document.
function consoleWithTransport() {
    const listeners = [];
    const buttons = new Map(['play-next', 'announce-next-singer', 'pause-resume', 'stop', 'restart'].map((n) => [n, new FakeElement('BUTTON')]));
    const body = new FakeElement('BODY');
    const doc = {
        body,
        activeElement: body,
        addEventListener(type, fn) { if (type === 'keydown') listeners.push(fn); },
        querySelector(selector) {
            const match = /^\[data-kh-shortcut="(.+)"\]$/.exec(selector);
            return match ? buttons.get(match[1]) ?? null : null;
        },
        querySelectorAll: () => [],
    };

    vm.runInNewContext(fs.readFileSync(shortcutsPath, 'utf8'), {
        document: doc,
        window: { KHostBrowserKeys: { isTextEntry: () => false } },
        Element: FakeElement,
        HTMLElement: FakeElement,
    });

    const press = (key, { repeat = false, shiftKey = false, altKey = false } = {}) => {
        const event = {
            key, repeat, shiftKey, altKey, target: body, ctrlKey: true, metaKey: false, defaultPrevented: false,
            preventDefault() { this.defaultPrevented = true; },
            stopPropagation() {},
        };
        for (const fn of listeners) fn(event);
        return event;
    };

    return { buttons, press };
}

test('CtrlEnter_ClicksPlayNextOnce', () => {
    const { buttons, press } = consoleWithTransport();

    press('Enter');

    assert.equal(buttons.get('play-next').clicks, 1);
});

test('CtrlEnter_HeldDown_ClicksPlayNextOnlyForTheFirstPress', () => {
    const { buttons, press } = consoleWithTransport();

    press('Enter');
    const repeat = press('Enter', { repeat: true });
    press('Enter', { repeat: true });

    assert.equal(buttons.get('play-next').clicks, 1);
    // Still the console's key: a repeat isn't handed on to whatever has focus.
    assert.equal(repeat.defaultPrevented, true);
});

test('CtrlEnter_PressedAgainAfterLettingGo_ClicksAgain', () => {
    const { buttons, press } = consoleWithTransport();

    press('Enter');
    press('Enter');

    assert.equal(buttons.get('play-next').clicks, 2);
});

for (const [name, key, mods] of [
    ['announce-next-singer', 'Enter', { shiftKey: true }],
    ['pause-resume', 'Enter', { altKey: true }],
    ['stop', 'Backspace', {}],
    ['restart', 'Backspace', { altKey: true }],
]) {
    test(`${name}_HeldDown_ClicksOnlyForTheFirstPress`, () => {
        const { buttons, press } = consoleWithTransport();

        press(key, mods);
        press(key, { ...mods, repeat: true });

        assert.equal(buttons.get(name).clicks, 1);
    });
}

test('CtrlAltBackspace_ClicksRestartNotStop', () => {
    const { buttons, press } = consoleWithTransport();

    press('Backspace', { altKey: true });

    assert.equal(buttons.get('restart').clicks, 1);
    assert.equal(buttons.get('stop').clicks, 0);
});

test('CtrlBackspace_ClicksStopNotRestart', () => {
    const { buttons, press } = consoleWithTransport();

    press('Backspace');

    assert.equal(buttons.get('stop').clicks, 1);
    assert.equal(buttons.get('restart').clicks, 0);
});
