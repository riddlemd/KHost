window.scrollIntoViewSmooth = function(selector) {
    const element = document.querySelector(selector);
    if (element) {
        element.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    }
};

// A field that failed validation in an area not shown would leave Save looking dead: show the
// first such area (its button down the left), then bring the message into view once it is drawn.
window.showVenueErrors = function(selector) {
    const dialog = document.querySelector(selector);
    const message = dialog && dialog.querySelector('.kh-venue-area .validation-message');
    if (!message) return;

    // A search hiding the field hides its message with it, and Save would seem to do nothing: the
    // error wins, so the search is cleared (through the box, as the clear button does).
    const search = dialog.querySelector('.kh-settings-search__input');
    if (search && search.value && message.closest('[data-kh-search-hidden]')) {
        search.value = '';
        search.dispatchEvent(new Event('input', { bubbles: true }));
    }

    const area = message.closest('.kh-venue-area');
    if (!area.classList.contains('kh-venue-area--active')) {
        const button = dialog.querySelector('[data-area="' + area.dataset.area + '"]:not(.kh-venue-area)');
        if (button) button.click();
    }
    requestAnimationFrame(function() {
        requestAnimationFrame(function() { message.scrollIntoView({ block: 'center' }); });
    });
};

// The venue dialog: a new area starts from its top; a section's jump brings its title to the top.
window.scrollToTop = function(selector) {
    const element = document.querySelector(selector);
    if (element) element.scrollTop = 0;
};

window.scrollToStart = function(selector) {
    const element = document.querySelector(selector);
    if (element) element.scrollIntoView({ behavior: 'smooth', block: 'start' });
};

// A note cut short in a two-column settings row shows its whole text on hover. Set as the pointer
// arrives rather than in markup, so the wording lives once and only a truncated note gets one.
document.addEventListener('mouseover', function(event) {
    const note = event.target instanceof Element && event.target.closest('.kh-venue-settings--columns .kh-venue-settings__row .kh-note');
    if (!note) return;

    note.title = note.scrollWidth > note.clientWidth ? note.textContent.replace(/\s+/g, ' ').trim() : '';
});

window.focusFirstInput = function(container) {
    const el = container.querySelector('[autofocus]')
        ?? container.querySelector('input:not([type=hidden]):not([readonly]), textarea, select');
    // A dialog with nothing to type in takes focus itself: opened by a shortcut, focus would
    // otherwise stay behind it (in the song search, say), where its keys read as typing there.
    (el ?? container).focus({ preventScroll: true });
};

// A closed dialog leaves the DOM with focus inside it, which drops the keyboard on <body>: a host who
// removed a singer with Delete would need Ctrl+3 again before the next key did anything. So hand
// focus back to whatever held it before the first dialog opened, unless something has taken it since.
(function () {
    let lastOutside = null;
    let dialogWasOpen = false;

    document.addEventListener('focusin', function (event) {
        if (!(event.target instanceof Element) || !event.target.closest('.kh-scrim'))
            lastOutside = event.target;
    });

    // Acts only as the last dialog goes. Every Blazor render lands here, and focus on <body> at any
    // other moment is the host's own click on empty space, which is not to be undone.
    new MutationObserver(function () {
        const open = document.querySelector('.kh-scrim') !== null;
        const closing = dialogWasOpen && !open;
        dialogWasOpen = open;
        if (!closing) return;

        const active = document.activeElement;
        if (active && active !== document.body) return;

        if (lastOutside && lastOutside.isConnected && typeof lastOutside.focus === 'function')
            lastOutside.focus();
    }).observe(document.documentElement, { childList: true, subtree: true });
})();
