// Everything the screen shows around the words is a component, and each one lives in its own file
// under components/: it builds its element once and redraws it from its content, nothing else.
// Where a component goes, how big and when is the layout's business (screen-layout.js), so a
// component file never places, sizes or hides itself for a moment of the night.
//
// The host describes the same components once in KHost.Common (ScreenComponents.cs); the key, kind
// and moments here restate that description, and a test holds the two together.

/// Every moment of the night, in its order, as the host's wire keys spell them. Singing is the whole
/// song, intro to last note; between singers is everything else (the next-singer card, break music,
/// an ad, the idle picture).
const SCREEN_MOMENTS = ['between', 'singing'];

/// The moments of a song: a component shown at any of them keeps its room for the whole song.
const SCREEN_SONG_MOMENTS = ['singing'];

/// The parts of a moment the screen tells apart for itself (not moments a host ticks): a song's
/// intro (the intro card is up), words and outro, and between singers the next-singer card.
const SCREEN_PARTS = ['intro', 'words', 'outro', 'next-singer-card'];

/// Registered components by key, in the order they registered (the host's order, by script order).
const SCREEN_COMPONENTS = new Map();

/// Adds a component.
///  - `create(doc, ctx)` builds its element, once per page.
///  - `update(element, content, ctx)` redraws it from the host's content (null: nothing to show);
///    false back means there is nothing to show after all (a marquee with no names and no line).
///    Called again with the same content whenever the theme moves, so it must be cheap then.
///  - `band`: stretches across its row and stacks with the row's other bands; else a badge.
///  - `sized`: the layout's size step applies to it (the marquee has its own text size).
///  - `moments`: the moments it has anything to show at; any other tick does nothing.
///  - `placeholder`: content drawn, out of sight, to hold its room through a song while it has
///    none of its own (Up next with nobody queued), so the words keep their size.
///  - `hiddenIn`: parts (SCREEN_PARTS) it sits out because something else says the same thing then
///    (Song & artist under the intro card, Up next under the next-singer card). In a song it keeps
///    its room out of sight, so the words keep their size; between singers it gives the room back.
///  - `placed(element, placement, ctx)`: told its row, size, state and neighbours after each pass.
function registerComponent(key, {
    create,
    update,
    band = false,
    sized = true,
    moments = SCREEN_MOMENTS,
    placeholder = null,
    hiddenIn = [],
    placed = null,
} = {}) {
    if (typeof create !== 'function' || typeof update !== 'function') throw new Error(`component ${key} needs create and update`);

    SCREEN_COMPONENTS.set(key, {
        key,
        create,
        update,
        band: band === true,
        sized: sized !== false,
        moments: SCREEN_MOMENTS.filter((m) => moments.includes(m)),
        placeholder,
        hiddenIn: SCREEN_PARTS.filter((p) => hiddenIn.includes(p)),
        placed,
    });
}

/// The registration for a key, or null for one this page does not know.
function screenComponent(key) {
    return SCREEN_COMPONENTS.get(key) || null;
}

/// A label in small capitals, the line that matters, and an optional quieter one: the song, singer
/// and up-next components share this look. Built as nodes, never markup: singers type their names.
function createScreenChip(doc, modifier, label) {
    const chip = doc.createElement('div');
    chip.className = `kh-chip kh-chip--${modifier}`;

    const labelEl = doc.createElement('span');
    labelEl.className = 'kh-chip__label';
    labelEl.textContent = label;
    const main = doc.createElement('span');
    main.className = 'kh-chip__main';
    const sub = doc.createElement('span');
    sub.className = 'kh-chip__sub';
    sub.hidden = true;

    chip.appendChild(labelEl);
    chip.appendChild(main);
    chip.appendChild(sub);
    return chip;
}

/// Writes a chip's two lines; no main line is nothing to show.
function setScreenChip(chip, main, sub) {
    const [, mainEl, subEl] = chip.children;
    mainEl.textContent = main || '';
    subEl.textContent = sub || '';
    subEl.hidden = !sub;
    return !!main;
}
