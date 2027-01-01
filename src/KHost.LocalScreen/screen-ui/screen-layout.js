// Puts the components (screen-components.js) where the venue's layout says: two rows, one along the
// top edge and one along the bottom, each ordered left to right, and the words in everything between
// them at full width. It decides the moment of the night itself, from the words' own clock and the
// host's screen state, so a component comes and goes with the song rather than with a round trip.
//
// The page's stylesheet does the geometry (index.html, #screen-layout): a row is a flex line as tall
// as its tallest component; the bands in a row (marquee, lyric bar) share one stretching column and
// stack in it, first in the row's order on top; a row with no band shown has a gap that takes the
// spare width, so components before it sit left and after it sit right. This only puts nodes in
// order and marks them with data attributes, so nothing here measures anything.
//
// Words never resize mid-song: during a song, a component shown at any moment of the song keeps its
// room for the whole song, drawn out of sight while its ticks hide it, and held by its placeholder
// while it has nothing of its own to show. Between songs the rows change freely.
//
// The host sends the layout whole (on connect, on a venue change, and on every edit while a draft is
// previewed), so placing again has to be cheap: nodes move only when their place changes.

const SCREEN_ROWS = ['top', 'bottom'];
const SCREEN_SIZES = ['small', 'medium', 'large', 'extra-large'];

/// The host's layout as the page places it: one entry per known component, in registration order,
/// with a row it knows (else off), its order, a size it knows (else medium) and only moments both it
/// and the component know; each row's gap (how many components sit before it), and the edge margin.
/// A component the host did not list is off; a later duplicate is ignored.
function screenLayoutNormalize(message) {
    const listed = Array.isArray(message && message.items) ? message.items : [];

    const items = [...SCREEN_COMPONENTS.values()].map((component, index) => {
        const entry = listed.find((e) => e && e.key === component.key) || {};
        return {
            key: component.key,
            name: typeof entry.name === 'string' && entry.name ? entry.name : component.key,
            row: SCREEN_ROWS.includes(entry.row) ? entry.row : 'off',
            order: Number.isFinite(entry.order) ? entry.order : 0,
            index,
            size: SCREEN_SIZES.includes(entry.size) ? entry.size : 'medium',
            moments: Array.isArray(entry.moments) ? component.moments.filter((m) => entry.moments.includes(m)) : [],
        };
    });

    const gap = (value) => (Number.isFinite(value) && value > 0 ? Math.floor(value) : 0);
    // Each edge its own, a percent of the shorter side; anything but a positive number is the
    // screen's own.
    const sent = (message && message.edgeMargins) || {};
    const margin = (edge) => {
        const value = Number(sent[edge]);
        return Number.isFinite(value) && value > 0 ? value : 0;
    };

    return {
        items,
        gaps: { top: gap(message && message.topGap), bottom: gap(message && message.bottomGap) },
        edgeMargins: { top: margin('top'), bottom: margin('bottom'), left: margin('left'), right: margin('right') },
        // A layout being edited: everything placed shows, a stand-in for what has nothing to say.
        draft: !!(message && message.draft === true),
    };
}

/// A row's components left to right: by their order, ties in registration order.
function screenLayoutRow(layout, row) {
    return layout.items
        .filter((entry) => entry.row === row)
        .sort((a, b) => a.order - b.order || a.index - b.index)
        .map((entry) => entry.key);
}

/// The moment of the night. `state` is the host's screen state (performanceUnderWay); `words` is when the song's first page shows and when its outro starts, or
/// null for a song with no timed words or none at all; `t` is the song clock (null when nothing
/// holds a song).
///
/// A song is under way while the host says a performance is, or while words are loaded and
/// something holds the song: all of it is singing. Anything else is between singers (the next-singer
/// card, break music, an ad and the idle picture alike).
function screenLayoutMoment({ state = null, words = null, t = null } = {}) {
    return screenLayoutSongPart({ state, words, t }) !== null ? 'singing' : 'between';
}

/// Which part of a song is under way (SCREEN_SONG_PARTS), or null outside one. Before the first page
/// is the intro, after the outro starts the outro; a song with no timed words is all words.
function screenLayoutSongPart({ state = null, words = null, t = null } = {}) {
    const performing = !!(state && state.performanceUnderWay);
    const holding = t !== null && t !== undefined;
    if (!performing && !(words && holding)) return null;

    if (!words) return 'words';
    if (!holding || (words.firstPageAt !== null && words.firstPageAt !== undefined && t < words.firstPageAt)) return 'intro';
    if (words.outroFrom !== null && words.outroFrom !== undefined && t > words.outroFrom) return 'outro';
    return 'words';
}

/// What a placed component is at this moment: 'on'; 'reserved' (keeps its room, drawn out of
/// sight), during a song for one shown at some moment of the song, so the words are fitted once per
/// song rather than every time it comes or goes; or 'off' (takes no room).
/// `has` says it has something to show; `canHold` that it can hold its room without (a placeholder).
/// `hiddenIn` and `part`: the parts the component sits out and the part under way. Sitting out part
/// of a song it keeps its room; between singers it gives it back, there being no words to keep still.
function screenLayoutState(entry, moment, { has = true, canHold = false, hiddenIn = [], part = null } = {}) {
    if (!entry || entry.row === 'off') return 'off';
    if (has && entry.moments.includes(moment)) {
        if (part === null || !hiddenIn.includes(part)) return 'on';
        return SCREEN_SONG_MOMENTS.includes(moment) ? 'reserved' : 'off';
    }

    const song = SCREEN_SONG_MOMENTS.includes(moment);
    const ofTheSong = entry.moments.some((m) => SCREEN_SONG_MOMENTS.includes(m));
    if (song && ofTheSong && (has || canHold)) return 'reserved';

    return 'off';
}

/// `clock` answers the song position in seconds, or null when nothing is holding the song.
/// Keeps `--kh-words-top` and `--kh-words-bottom` on `style` at the words' area's distance from the top
/// and the bottom of the layout, so a picture that carries its own words (a CD+G) is fitted between the
/// rows rather than under them, where the marquee would hide its top line. A CD+G is nearly 4:3, so on a
/// wide screen it only shrinks inside the bars beside it. `onChange` hears each new area; returns a
/// function that measures again.
function followWordsArea({
    words,
    root,
    style,
    ResizeObserverType = typeof ResizeObserver === 'function' ? ResizeObserver : null,
    onChange = () => {},
}) {
    let top = null;
    let bottom = null;

    function measure() {
        const offset = words.offsetTop || 0;
        const nextTop = Math.max(0, Math.round(offset));
        const nextBottom = Math.max(0, Math.round((root.clientHeight || 0) - offset - (words.offsetHeight || 0)));
        if (nextTop === top && nextBottom === bottom) return;
        top = nextTop;
        bottom = nextBottom;
        style.setProperty('--kh-words-top', `${top}px`);
        style.setProperty('--kh-words-bottom', `${bottom}px`);
        onChange({ top, bottom });
    }

    // The words' area changes size whenever a row grows, shrinks, comes or goes, and the layout with the window.
    if (ResizeObserverType) {
        const observer = new ResizeObserverType(measure);
        observer.observe(words);
        observer.observe(root);
    }

    measure();
    return measure;
}

/// `root` is the layout (#screen-layout), `rows` its two rows, `wordsLayer` the words' area where a
/// component may put something of its own (the lyric bar's outro box).
function createScreenLayout({
    doc = document,
    root = doc.getElementById('screen-layout'),
    rows = {
        top: doc.getElementById('screen-row-top'),
        bottom: doc.getElementById('screen-row-bottom'),
    },
    wordsLayer = doc.getElementById('lyric-outro'),
    clock = () => null,
    requestFrame = (f) => requestAnimationFrame(f),
    setTimer = setTimeout,
    clearTimer = clearTimeout,
    ResizeObserverType = typeof ResizeObserver === 'function' ? ResizeObserver : null,
} = {}) {
    let layout = screenLayoutNormalize(null);
    let state = { performanceUnderWay: false };
    let words = null;
    let moment = null;
    let part = null;
    // Whether the next-singer card is up (the screen chrome says so).
    let nextSingerCard = false;

    // The part under way: a song's own, else the next-singer card while it is up.
    function partOf(now) {
        return screenLayoutSongPart(now) ?? (nextSingerCard ? 'next-singer-card' : null);
    }
    let placedListener = null;

    // What a component's own say needs: the theme's colors, the song clock, and a way to ask for
    // another pass when it finds out by itself that it has nothing to show (a logo that will not load).
    const ctx = {
        doc,
        clock,
        wordsLayer,
        theme: {},
        requestFrame,
        setTimer,
        clearTimer,
        ResizeObserverType,
        refresh: () => apply(),
    };

    // Off components wait here, out of the page's flow, so a marquee can still be built and measured
    // once it comes back, and nothing reloads.
    const parked = doc.createElement('div');
    parked.className = 'kh-parked';
    if (root) root.appendChild(parked);

    // Each row's band column and gap; built once, moved in and out of their row.
    const stacks = {};
    const gaps = {};
    for (const row of SCREEN_ROWS) {
        stacks[row] = doc.createElement('div');
        stacks[row].className = 'kh-bandstack';
        gaps[row] = doc.createElement('div');
        gaps[row].className = 'kh-gap';
        gaps[row].dataset.row = row;
    }

    // One element per component, built up front: the player reaches the lyric bar's at once.
    const slots = new Map();
    for (const component of SCREEN_COMPONENTS.values()) {
        const element = component.create(doc, ctx);
        element.dataset.component = component.key;
        element.dataset.kind = component.band ? 'band' : 'badge';
        parked.appendChild(element);
        slots.set(component.key, {
            component,
            element,
            content: null,
            has: false,
            standIn: false,
            placement: null,
            draftElement: null,
        });
    }

    /// A draft's stand-in for a component with nothing to show right now: its name in a dashed
    /// outline, shaped like it (a band's strip, a badge's block at its size), so the host sees where
    /// it goes and what room it takes.
    function draftStandIn(slot, entry) {
        if (!slot.draftElement) {
            slot.draftElement = doc.createElement('div');
            slot.draftElement.className = 'kh-draft-stand-in';
            slot.draftElement.dataset.component = slot.component.key;
            slot.draftElement.dataset.kind = slot.component.band ? 'band' : 'badge';
        }
        if (slot.draftElement.textContent !== entry.name) slot.draftElement.textContent = entry.name;
        return slot.draftElement;
    }

    /// What stands for a component in its row: itself, or in a draft its stand-in when it has
    /// nothing to show.
    function shownElement(key) {
        const slot = slots.get(key);
        return layout.draft && !hasContent(slot) ? draftStandIn(slot, entryOf(key)) : slot.element;
    }

    function hasContent(slot) {
        return slot.has && !slot.element.hidden;
    }

    function draw(slot, content) {
        const result = slot.component.update(slot.element, content, ctx);
        return content !== null && content !== undefined && result !== false;
    }

    /// Puts exactly `nodes` in `parent`, in order, moving only what is out of place: a node that
    /// leaves and comes back restarts its animations (the marquee's scroll).
    function fill(parent, nodes) {
        nodes.forEach((node, index) => {
            if (parent.children[index] !== node) parent.insertBefore(node, parent.children[index] || null);
        });
        while (parent.children.length > nodes.length) parent.removeChild(parent.children[nodes.length]);
    }

    function setData(node, name, value) {
        if (value === null || value === undefined) {
            if (name in node.dataset) delete node.dataset[name];
        } else if (node.dataset[name] !== value) {
            node.dataset[name] = value;
        }
    }

    function entryOf(key) {
        return layout.items.find((e) => e.key === key);
    }

    function apply() {
        const now = { state, words, t: clock() };
        moment = screenLayoutMoment(now);
        part = partOf(now);
        const placements = new Map();

        // Each component's state first: a row's shape depends on which of its bands are up.
        const states = new Map();
        for (const [key, slot] of slots) {
            const entry = entryOf(key);
            const has = hasContent(slot);
            const canHold = !!slot.component.placeholder;
            // A draft shows everything placed, whatever the moment, so its arrangement can be seen.
            const st = layout.draft ? (entry && entry.row !== 'off' ? 'on' : 'off') : screenLayoutState(entry, moment, { has, canHold, hiddenIn: slot.component.hiddenIn, part });

            // Holding a song's room with nothing of its own: drawn from its placeholder, out of sight.
            if (st === 'reserved' && !has && !slot.standIn) {
                draw(slot, slot.component.placeholder);
                slot.standIn = true;
            }
            states.set(key, st);
        }

        for (const row of SCREEN_ROWS) {
            const keys = screenLayoutRow(layout, row);
            const gapAt = Math.min(layout.gaps[row], keys.length);
            const shown = keys.filter((key) => states.get(key) !== 'off');
            const bands = shown.filter((key) => slots.get(key).component.band);
            const gapIdle = bands.length > 0 || shown.length === 0;

            const sequence = [...keys.slice(0, gapAt), null, ...keys.slice(gapAt)];
            const nodes = [];
            for (const key of sequence) {
                if (key === null) { nodes.push(gaps[row]); continue; }
                if (states.get(key) === 'off') continue;
                if (slots.get(key).component.band) {
                    if (key === bands[0]) nodes.push(stacks[row]);
                    continue;
                }
                nodes.push(shownElement(key));
            }

            fill(rows[row], nodes);
            fill(stacks[row], bands.map((key) => shownElement(key)));
            setData(gaps[row], 'idle', gapIdle ? 'true' : 'false');

            // A band's neighbors in its column, toward the screen's edge and toward the words: the
            // top row's column runs from its edge down, the bottom row's from the words down.
            const towardEdge = row === 'top' ? -1 : 1;
            bands.forEach((key, i) => {
                const neighbor = (step) => bands[i + step] || null;
                placements.set(key, {
                    outer: neighbor(towardEdge) || 'edge',
                    inner: neighbor(-towardEdge) || 'words',
                });
            });
        }

        for (const [key, slot] of slots) {
            const entry = entryOf(key);
            const st = states.get(key);
            const element = slot.element;

            // Off, or stood in for by its draft outline: back out of sight, still built.
            if ((st === 'off' || !element.parentNode) && element.parentNode !== parked) parked.appendChild(element);
            if (slot.draftElement) setData(slot.draftElement, 'size', slot.component.sized ? entry.size : null);

            setData(element, 'layoutState', st);
            setData(element, 'row', st === 'off' ? null : entry.row);
            setData(element, 'size', slot.component.sized ? entry.size : null);

            const neighbors = placements.get(key) || { outer: 'edge', inner: 'words' };
            const placement = { row: entry.row, size: entry.size, state: st, outer: neighbors.outer, inner: neighbors.inner };
            const previous = slot.placement;
            slot.placement = placement;
            if (slot.component.placed && !(previous && Object.keys(placement).every((k) => previous[k] === placement[k]))) {
                slot.component.placed(element, placement, ctx);
            }
        }

        // Each edge's inset, a percent of the shorter side, which pads the rows along it: the bands
        // move in with the badges. The stylesheet's own when the venue left it at zero.
        const style = doc.documentElement.style;
        for (const [edge, margin] of Object.entries(layout.edgeMargins)) {
            if (margin > 0) style.setProperty(`--kh-edge-${edge}`, `${margin}vmin`);
            else style.removeProperty(`--kh-edge-${edge}`);
        }

        if (placedListener) placedListener(moment);
    }

    let frameFailed = false;

    /// Asks for the next frame whatever this one does: the clock-driven changes are seen only here,
    /// so one throw must not end them for the night. Said once, not every frame.
    function loop() {
        try {
            tick();
        } catch (e) {
            if (!frameFailed) console.error(`screen layout frame: ${(e && e.stack) || e}`);
            frameFailed = true;
        }
        requestFrame(loop);
    }

    /// Places again only when the moment, or the part of the song, has moved: a clock read and two
    /// comparisons, every frame. The part moves no room (a component sitting a part out keeps its).
    function tick() {
        const now = { state, words, t: clock() };
        if (screenLayoutMoment(now) !== moment || partOf(now) !== part) apply();
        return moment;
    }

    // Asks the clock at once, so the page builds this only once the clock's own parts exist.
    apply();
    requestFrame(loop);

    return {
        /// The moment the screen last placed for.
        get moment() { return moment; },

        /// The next-singer card going up or down, so a component that says the same sits it out.
        setNextSingerCard(up) {
            if (nextSingerCard === !!up) return;
            nextSingerCard = !!up;
            apply();
        },

        tick,

        /// The venue's layout (the host's `screen-layout` message), whole.
        setLayout(message) {
            layout = screenLayoutNormalize(message);
            apply();
        },

        /// What a component shows (the host's `screen-component` content), whole; null for nothing.
        setContent(key, content) {
            const slot = slots.get(key);
            if (!slot) return;

            slot.content = content === undefined ? null : content;
            slot.has = draw(slot, slot.content);
            slot.standIn = false;
            apply();
        },

        /// The host's screen state (`screen-state`): whether a performance is under way.
        setState(message) {
            state = {
                performanceUnderWay: !!(message && message.performanceUnderWay),
            };
            apply();
        },

        /// The loaded song's words as the moment reads them: `firstPageAt` and `outroFrom` in song
        /// seconds, or null for no timed words.
        setWords(next) {
            words = next || null;
            apply();
        },

        /// The venue's colors (the `screen-theme` message): every component is redrawn with them.
        setTheme(message) {
            ctx.theme = message || {};
            for (const slot of slots.values()) {
                if (slot.content !== null) slot.has = draw(slot, slot.content);
                else if (slot.standIn) draw(slot, slot.component.placeholder);
            }
            apply();
        },

        /// A component's element, or null for a key this page does not know.
        element(key) {
            const slot = slots.get(key);
            return slot ? slot.element : null;
        },

        /// Each row as placed: its element, its components left to right (shown or not, as the
        /// layout orders them) and how many sit before its gap; with each component's element.
        rows() {
            return Object.fromEntries(SCREEN_ROWS.map((row) => [row, {
                element: rows[row],
                keys: screenLayoutRow(layout, row),
                gap: Math.min(layout.gaps[row], screenLayoutRow(layout, row).length),
                gapElement: gaps[row],
            }]));
        },

        /// Called with the moment after every pass, for a preview that reports what the words got.
        onPlaced(listener) { placedListener = listener || null; },

        /// Places everything again now, for a change this does not hear of itself.
        refresh: apply,
    };
}
