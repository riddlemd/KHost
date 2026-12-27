// Global console chords, matched here so ordinary typing never crosses the Blazor circuit. Each one
// focuses or clicks a [data-kh-shortcut] element, so the element's own guards still decide.
// Accel is Ctrl or Cmd: the hints read "ctrl", but a host on a Mac reaches for Cmd.
// Which browser shortcuts are cancelled is browser-keys.js's business, not this file's.
// None of them reach the page behind an open dialog: a chord there moves focus, or the queue, out
// from under the question the dialog is asking.
(function () {
    // Matched on the key's position, not its character: AZERTY's Ctrl+1 reports key "&".
    const focusTargets = {
        Digit1: 'new-singer', Numpad1: 'new-singer',
        Digit2: 'media-search', Numpad2: 'media-search',
        Digit3: 'singer-queue', Numpad3: 'singer-queue',
        Digit4: 'singer-songs', Numpad4: 'singer-songs'
    };

    document.addEventListener('keydown', function (event) {
        if (!(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) return;

        const name = focusTargets[event.code];
        if (!name || document.querySelector('.kh-scrim')) return;

        const target = document.querySelector('[data-kh-shortcut="' + name + '"]');

        // Off the console, or nothing to focus (no singers, nobody selected): leave the key alone.
        if (!target) return;

        event.preventDefault();
        target.focus();

        // Typing replaces what is there. The shortcut is for starting a new search, and a host
        // who wanted to append can still click.
        if (typeof target.select === 'function') target.select();
    });
})();

// Keys inside a keyboard-navigable list. Blazor's own handler still runs; preventDefault only cancels
// the browser's default — without it macOS beeps and the list scrolls under the selection.
(function () {
    const LIST_KEYS = new Set(['ArrowUp', 'ArrowDown', 'Delete', 'Backspace']);

    document.addEventListener('keydown', function (event) {
        if (!LIST_KEYS.has(event.key) || event.ctrlKey || event.metaKey || event.altKey) return;

        if (event.target instanceof Element && event.target.closest('[data-kh-keylist]'))
            event.preventDefault();
    });

    // A focused button inside a list activates on Enter by itself; the list's own Enter (queue the
    // selected search result) must not run on top of it, or one press does two things.
    document.addEventListener('keydown', function (event) {
        if (event.key !== 'Enter' || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
        if (!(event.target instanceof Element)) return;

        const list = event.target.closest('[data-kh-keylist]');
        if (list && list !== event.target) event.stopPropagation();
    }, { capture: true });
})();

// Transport: Ctrl/Cmd+Enter plays the next queued song, add Shift to announce the next singer, add
// Alt to pause or resume; Ctrl/Cmd+Backspace stops, add Alt to restart the song. Outside text fields only, where Enter submits and
// Backspace deletes a word. Enter carries no OS/browser default the way a digit or a letter does,
// which is why the "go" actions get it rather than a letter Chrome or the OS already owns.
(function () {
    function chord(event) {
        if (!(event.ctrlKey || event.metaKey)) return null;

        if (event.key === 'Enter') {
            if (event.altKey) return event.shiftKey ? null : 'pause-resume';
            return event.shiftKey ? 'announce-next-singer' : 'play-next';
        }

        // Not with Shift: Cmd+Shift+Delete clears browsing data in Chrome and empties the Trash.
        if (event.key === 'Backspace' && !event.shiftKey) return event.altKey ? 'restart' : 'stop';

        return null;
    }

    // browser-keys.js loads before this script in both host pages (native.html, App.razor), so the one
    // rule is always there; ConsoleScriptOrderTests holds that order.
    function isTextEntry(element) {
        return window.KHostBrowserKeys.isTextEntry(element);
    }

    document.addEventListener('keydown', function (event) {
        const name = chord(event);
        if (!name || document.querySelector('.kh-scrim')) return;

        const target = event.target;
        if (target instanceof HTMLElement) {
            const tag = target.tagName;
            const skip = name === 'stop' || name === 'restart'
                ? isTextEntry(target)
                : tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable;
            if (skip) return;
        }

        const button = document.querySelector('[data-kh-shortcut="' + name + '"]');

        // Not rendered or disabled (nothing queued, nobody to announce, nothing loaded, already
        // stopping): leave the key alone, as for every other target that may be absent.
        if (!button || button.disabled) return;

        event.preventDefault();

        // A held key repeats its keydown, and each repeat would press again: a second start of the
        // same song, or a pause flipped back to playing. One press per press of the key.
        if (event.repeat) return;

        button.click();
    });
})();

// "?" opens help. Matched on event.key rather than the physical key code, since "?" is Shift+/ on a
// US layout and the code alone can't tell that apart from a bare "/". Clicking the header button
// that is already wired up avoids a second JSInterop path just for this one chord.
(function () {
    document.addEventListener('keydown', function (event) {
        if (event.key !== '?' || event.ctrlKey || event.metaKey || event.altKey) return;

        const target = event.target;
        if (target instanceof HTMLElement) {
            const tag = target.tagName;
            if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable)
                return;
        }

        // Already open: closing it is the toggle, not a second copy stacked on top. Over any other
        // dialog it does nothing.
        const closeBtn = document.querySelector('.kh-help-dialog .kh-dialog__close-btn');
        if (!closeBtn && document.querySelector('.kh-scrim')) return;

        const button = closeBtn ?? document.querySelector('[data-kh-shortcut="help"]');
        if (!button) return;

        event.preventDefault();
        button.click();
    });
})();

// Esc closes the dialog on top, as its header X does (an edit dialog with changes asks first). It
// clicks that dialog's [data-kh-escape] target, so no key crosses the circuit for typing. An open
// DropdownMenu shuts first the same way, through its overlay's [data-kh-menu-escape]: one opened in
// the top dialog, or any when no dialog is up, but never one left open behind a dialog. Left alone
// when something inside took the key first: a ComboBox or other open menu shuts on Esc itself.
(function () {
    // Things on top come later in page order.
    function last(list) {
        return list.length ? list[list.length - 1] : null;
    }

    document.addEventListener('keydown', function (event) {
        if (event.key !== 'Escape' || event.defaultPrevented) return;
        if (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;

        // A DropdownMenu's trigger and a SplitButton's toggle read aria-expanded too, and keep focus
        // once clicked, but their menus leave Esc to this script.
        const target = event.target;
        const owner = target instanceof Element ? target.closest('[aria-expanded="true"], [data-menu-open="true"]') : null;
        if (owner && !owner.matches('.kh-dropdown__trigger, .kh-split-btn__toggle')) return;

        const escape = last(document.querySelectorAll('.kh-dialog [data-kh-escape]'));
        const top = escape ? escape.closest('.kh-dialog') : null;

        const menu = last(Array.prototype.filter.call(
            document.querySelectorAll('[data-kh-menu-escape]'), (m) => !top || top.contains(m)));
        if (menu) {
            event.preventDefault();
            menu.click();
            return;
        }

        if (!escape) return;

        event.preventDefault();

        // A text box still being typed in tells .NET only on blur (its change event), and click()
        // moves no focus: blur it first, or the dialog sees no change and closes on the edit.
        const active = document.activeElement;
        if (top && active && active !== top && top.contains(active) && typeof active.blur === 'function')
            active.blur();

        escape.click();
    });
})();

// A click on the dimmed area around a dialog closes it as Esc does, when App Settings turns that on
// (the dialog then marks its scrim with data-kh-outside-close). It clicks the same [data-kh-escape]
// target, so an edit dialog with changes still asks first. The press must both start and end on the
// dimmed area: a click lands on what its two ends share, so selecting text in a box and letting go
// past the dialog's edge (or pressing outside and letting go inside) reaches the scrim as a click
// too, and neither is a click outside.
(function () {
    let pressed = null;

    function scrimUnder(event) {
        const target = event.target;
        return target instanceof Element && target.matches('.kh-scrim[data-kh-outside-close]') ? target : null;
    }

    document.addEventListener('mousedown', function (event) {
        pressed = event.button === 0 ? scrimUnder(event) : null;
    }, true);

    document.addEventListener('mouseup', function (event) {
        if (scrimUnder(event) !== pressed) pressed = null;
    }, true);

    document.addEventListener('click', function (event) {
        const scrim = scrimUnder(event);
        const began = pressed;
        pressed = null;
        if (!scrim || scrim !== began) return;

        // A press outside already took focus from any text box, so its change has gone ahead.
        const escape = scrim.querySelector(':scope > .kh-dialog > [data-kh-escape]');
        if (escape) escape.click();
    });
})();

// Ctrl/Cmd+B opens the Sound Board, and closes it while it is up. Over any other dialog it does
// nothing, like "?". Matched on the key's position, so it works on any layout.
(function () {
    document.addEventListener('keydown', function (event) {
        if (event.code !== 'KeyB' || !(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) return;

        const closeBtn = document.querySelector('.kh-sound-board .kh-dialog__close-btn');
        if (!closeBtn && document.querySelector('.kh-scrim')) return;

        const button = closeBtn ?? document.querySelector('[data-kh-shortcut="sound-board"]');
        if (!button) return;

        event.preventDefault();
        button.click();
    });
})();
