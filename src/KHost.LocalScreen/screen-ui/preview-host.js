// The venue editor's preview is the real screen page in an iframe (ScreenPage.Build in Preview mode
// inlines this before player.js). No host is behind it: the console posts the page messages the host
// would send, and this hands them to the page as the host's bridge would. It also holds the song
// clock at a moment of the night the console picks, lets the console's user drag components between
// and along the rows (the console applies the move and sends a new layout; nothing moves here), and
// reports after every layout pass how much of the screen the words got.
//
// Messages from the parent, all marked `khostPreview`:
//   {khostPreview:'messages', messages:[...]}  page messages, delivered in order
//   {khostPreview:'moment', moment}            between | singing (anything else is between)
//   {khostPreview:'editable', on}              components can be dragged and picked
//   {khostPreview:'backdrop', backdrop}        dark | white | black | photo: what the stage shows behind
//                                              everything, to judge contrast (anything else is dark)
// Posted to the parent:
//   {khostPreview:'moved', key, row, index, gapIndex}  a component dropped (index among the row's
//                                                     components; gapIndex: how many sit on the
//                                                     row's left side once it is there)
//   {khostPreview:'picked', key}                       a component clicked
//   {khostPreview:'metrics', wordsHeight, topOverflow, bottomOverflow}

/// How far the pointer travels before a press is a drag rather than a click, in CSS pixels.
const PREVIEW_DRAG_THRESHOLD = 5;

const PREVIEW_MOMENTS = ['between', 'singing'];

const PREVIEW_BACKDROPS = ['dark', 'white', 'black', 'photo'];

/// Only the preview's own look: no window to move, no video behind the words (a backdrop instead),
/// and drop targets while something is dragged.
const PREVIEW_STYLE = `
.kh-titlebar, .kh-resize-edge { display: none !important; }
#stage { background:
    radial-gradient(40% 50% at 30% 40%, rgba(80, 60, 180, 0.38), transparent 70%),
    radial-gradient(35% 45% at 72% 62%, rgba(20, 110, 150, 0.30), transparent 70%),
    radial-gradient(30% 40% at 55% 20%, rgba(150, 40, 120, 0.22), transparent 70%),
    #05050a; }
#placeholder { display: none !important; }
:root[data-kh-backdrop="white"] #stage { background: #fff; }
:root[data-kh-backdrop="black"] #stage { background: #000; }
:root[data-kh-backdrop="photo"] #stage { background:
    radial-gradient(ellipse 30% 45% at 22% 60%, #f4f4f4 0 60%, transparent 61%),
    radial-gradient(ellipse 22% 30% at 70% 35%, #1a1a1a 0 55%, transparent 56%),
    repeating-linear-gradient(115deg, #d8d8d8 0 3%, #9a9a9a 3% 5%, #efefef 5% 9%, #2b2b2b 9% 10%),
    #888; }
:root[data-kh-editable="true"] .kh-row > [data-component],
:root[data-kh-editable="true"] .kh-bandstack > [data-component] { pointer-events: auto; cursor: grab; }
:root[data-kh-editable="true"] .kh-row [data-component]:hover { outline: 1px solid rgba(255, 255, 255, 0.5); outline-offset: 2px; }
:root[data-kh-dragging="true"] .kh-row { min-height: 9vh; outline: 2px dashed rgba(133, 88, 250, 0.9); outline-offset: -3px; background: rgba(133, 88, 250, 0.10); }
:root[data-kh-dragging="true"] .kh-row[data-over="true"] { background: rgba(133, 88, 250, 0.28); }
:root[data-kh-dragging="true"] .kh-row > .kh-gap { display: block; min-width: 4vw; border-left: 1px dashed rgba(255, 255, 255, 0.3); border-right: 1px dashed rgba(255, 255, 255, 0.3); }
:root[data-kh-dragging="true"] [data-kh-dragged="true"] { opacity: 0.4; }
.kh-drop-mark { position: absolute; top: 8%; bottom: 8%; width: 3px; border-radius: 2px; background: #fff; box-shadow: 0 0 6px #8558fa; pointer-events: none; }
`;

/// Where in the song a moment lands for these words: a held clock (seconds), or null for no song.
/// `lyrics` is the host's TimedLyrics, as the timed-lyrics message carries it. Singing: inside the
/// first page, on a word, so the words, the bar and every song component show as they will.
function previewClockFor(moment, lyrics) {
    if (!SCREEN_SONG_MOMENTS.includes(moment)) return null;

    const pages = ((lyrics && lyrics.pages) || []).slice().sort((a, b) => a.showFromSeconds - b.showFromSeconds);
    if (pages.length === 0) return 0;

    const first = pages[0];
    const firstPageAt = introCardFirstPageAt(lyrics);
    const syllables = (first.lines || []).flatMap((line) => line.syllables || []).filter((s) => s.text);
    if (syllables.length === 0) return Math.max(firstPageAt, (first.showFromSeconds + first.showUntilSeconds) / 2);
    const middle = syllables[Math.floor(syllables.length / 2)];
    return Math.max(firstPageAt, (middle.startSeconds + middle.endSeconds) / 2);
}

/// `win` is the preview's window (messages arrive on it), `parent` the console's (posts go there).
function createPreviewHost({
    win = window,
    doc = document,
    parent = win.parent,
    requestFrame = (f) => requestAnimationFrame(f),
} = {}) {
    let receiver = null;
    let page = null;
    const queue = [];

    let moment = null;
    let held;
    let editable = false;

    // The messages a moment replays or reads: the words, and the next-singer card for between.
    let timedLyrics = null;
    let nextSinger = null;

    if (doc.head && doc.createElement) {
        const style = doc.createElement('style');
        style.textContent = PREVIEW_STYLE;
        doc.head.appendChild(style);
    }

    function post(message) {
        if (parent && parent !== win) parent.postMessage(message, '*');
    }

    function deliver(message) {
        if (!message || typeof message.type !== 'string') return;
        if (message.type === 'timed-lyrics') timedLyrics = message;
        if (message.type === 'next-singer') nextSinger = message;

        if (!receiver || !page) { queue.push(message); return; }
        receiver(JSON.stringify(message));
    }

    function flush() {
        if (!receiver || !page) return;
        while (queue.length > 0) receiver(JSON.stringify(queue.shift()));
    }

    /// Holds the clock where the moment lands for the words held now, and tells the page what the
    /// host would: a performance under way for a song's moments, none between singers.
    function showMoment() {
        if (!moment || !page) return;

        held = previewClockFor(moment, timedLyrics && timedLyrics.lyrics);

        const song = SCREEN_SONG_MOMENTS.includes(moment);
        receiver(JSON.stringify({ type: 'screen-state', performanceUnderWay: song }));

        if (moment === 'between' && nextSinger) receiver(JSON.stringify(nextSinger));
        else page.clearNextSinger();

        page.layout.refresh();
    }

    // ── Metrics ─────────────────────────────────────────────────────────

    let metricsQueued = false;

    function measure() {
        metricsQueued = false;
        const root = doc.getElementById('screen-layout');
        const words = doc.getElementById('words');
        if (!root || !words) return;

        const height = root.getBoundingClientRect().height;
        if (!(height > 0)) return;

        const rows = page.layout.rows();
        const overflows = (row) => !!rows[row].element && rows[row].element.scrollWidth > rows[row].element.clientWidth + 1;
        post({
            khostPreview: 'metrics',
            wordsHeight: Math.max(0, Math.min(1, words.getBoundingClientRect().height / height)),
            topOverflow: overflows('top'),
            bottomOverflow: overflows('bottom'),
        });
    }

    /// After the pass's styles apply: one report a frame, however many passes it held.
    function queueMetrics() {
        if (metricsQueued) return;
        metricsQueued = true;
        requestFrame(measure);
    }

    // ── Dragging ────────────────────────────────────────────────────────

    let press = null;
    let mark = null;

    function rowAt(rows, y) {
        let best = null;
        let distance = Infinity;
        for (const row of SCREEN_ROWS) {
            const r = rows[row].element.getBoundingClientRect();
            const d = y < r.top ? r.top - y : y > r.bottom ? y - r.bottom : 0;
            if (d < distance) { distance = d; best = row; }
        }
        return best;
    }

    /// Where a drop at x lands in a row: how many of its components sit before it (the dragged one
    /// left out) and whether it lands before the row's gap. Only what is on screen has a place to
    /// measure; a drop lands right before the first of those whose middle is past x.
    function dropAt(rows, row, x, dragged) {
        const info = rows[row];
        const keys = info.keys.filter((key) => key !== dragged);
        let gapAt = info.gap;
        if (info.keys.indexOf(dragged) >= 0 && info.keys.indexOf(dragged) < info.gap) gapAt -= 1;

        // The gap is a place too: while dragging, the stylesheet shows it even in a row with a band,
        // since a band hidden at another moment hands the gap its space back.
        const sequence = [...keys.slice(0, gapAt), null, ...keys.slice(gapAt)];
        const rect = (item) => {
            const el = item === null ? info.gapElement : page.layout.element(item);
            if (!el || el.dataset.layoutState === 'off' || !el.getBoundingClientRect) return null;
            const r = el.getBoundingClientRect();
            return r.width > 0 || r.height > 0 ? r : null;
        };

        let at = -1;
        let lastShown = -1;
        sequence.forEach((item, i) => {
            const r = rect(item);
            if (!r) return;
            lastShown = i;
            if (at < 0 && x < r.left + r.width / 2) at = i;
        });
        if (at < 0) at = lastShown + 1;
        if (lastShown < 0) {
            const r = info.element.getBoundingClientRect();
            at = x < r.left + r.width / 2 ? 0 : sequence.length;
        }

        const before = sequence.slice(0, at);
        const gapBefore = before.includes(null);
        return {
            index: before.filter((item) => item !== null).length,
            beforeGap: !gapBefore,
            gapAt,
            markX: (() => {
                const r = sequence.slice(at).map(rect).find(Boolean);
                if (r) return r.left - 3;
                const back = before.map(rect).filter(Boolean).pop();
                return back ? back.right + 1 : null;
            })(),
        };
    }

    function showMark(rows, row, x) {
        const rowEl = rows[row].element;
        if (!mark) {
            mark = doc.createElement('i');
            mark.className = 'kh-drop-mark';
        }
        if (mark.parentNode !== rowEl) rowEl.appendChild(mark);
        const base = rowEl.getBoundingClientRect();
        mark.style.left = `${(x ?? base.left + 8) - base.left}px`;
        for (const r of SCREEN_ROWS) rows[r].element.dataset.over = r === row ? 'true' : 'false';
    }

    function endDrag() {
        if (mark && mark.parentNode) mark.parentNode.removeChild(mark);
        doc.documentElement.dataset.khDragging = 'false';
        if (press && press.element) delete press.element.dataset.khDragged;
        if (page) {
            const rows = page.layout.rows();
            for (const r of SCREEN_ROWS) if (rows[r].element) delete rows[r].element.dataset.over;
        }
        press = null;
    }

    function onPointerDown(event) {
        if (!editable || !page || event.button > 0) return;
        // Components only: the split between a row's sides is shown while dragging, as a guide, and
        // is not a thing to move.
        const target = event.target && event.target.closest ? event.target.closest('[data-component]') : null;
        if (!target) return;

        press = { key: target.dataset.component, element: target, x: event.clientX, y: event.clientY, dragging: false };
        if (event.preventDefault) event.preventDefault();
    }

    function onPointerMove(event) {
        if (!press) return;
        if (!press.dragging) {
            if (Math.hypot(event.clientX - press.x, event.clientY - press.y) < PREVIEW_DRAG_THRESHOLD) return;
            press.dragging = true;
            doc.documentElement.dataset.khDragging = 'true';
            press.element.dataset.khDragged = 'true';
        }

        const rows = page.layout.rows();
        const row = rowAt(rows, event.clientY);
        showMark(rows, row, dropAt(rows, row, event.clientX, press.key).markX);
    }

    function onPointerUp(event) {
        if (!press) return;
        const done = press;

        if (!done.dragging) {
            endDrag();
            if (done.key) post({ khostPreview: 'picked', key: done.key });
            return;
        }

        const rows = page.layout.rows();
        const row = rowAt(rows, event.clientY);
        const drop = dropAt(rows, row, event.clientX, done.key);
        endDrag();

        post({
            khostPreview: 'moved',
            key: done.key,
            row,
            index: drop.index,
            // Dropped left of the split, it joins the left side; right of it, the right side.
            gapIndex: drop.beforeGap ? drop.gapAt + 1 : drop.gapAt,
        });
    }

    function onMessage(event) {
        // Only the console that holds the preview drives it.
        if (parent && event.source !== parent) return;
        const data = event.data;
        if (!data || typeof data !== 'object') return;

        switch (data.khostPreview) {
            case 'messages':
                for (const message of Array.isArray(data.messages) ? data.messages : []) deliver(message);
                // A moment holds over whatever the batch changed: new words move where it lands.
                showMoment();
                break;
            case 'moment':
                if (!PREVIEW_MOMENTS.includes(data.moment)) return;
                moment = data.moment;
                showMoment();
                break;
            case 'backdrop':
                doc.documentElement.dataset.khBackdrop = PREVIEW_BACKDROPS.includes(data.backdrop) ? data.backdrop : 'dark';
                break;
            case 'editable':
                editable = data.on === true;
                doc.documentElement.dataset.khEditable = editable ? 'true' : 'false';
                if (!editable && press) endDrag();
                break;
            default:
                break;
        }
    }

    win.addEventListener('message', onMessage);
    doc.addEventListener('pointerdown', onPointerDown);
    doc.addEventListener('pointermove', onPointerMove);
    doc.addEventListener('pointerup', onPointerUp);
    doc.addEventListener('pointercancel', () => endDrag());
    if (win.addEventListener) win.addEventListener('resize', () => { if (page) queueMetrics(); });

    return {
        /// Stands in for the screen app's bridge: the page talks to no host here.
        bridge: {
            send() {},
            receive(callback) { receiver = callback; flush(); },
        },

        /// The song clock while a moment holds it: seconds, or null for no song; undefined when the
        /// page's own clock runs (no moment picked yet).
        heldClock() { return moment ? held : undefined; },

        /// The page's parts, handed over once player.js has built them.
        attach(parts) {
            page = parts;
            parts.layout.onPlaced(queueMetrics);
            flush();
            showMoment();
            queueMetrics();
        },

        get moment() { return moment; },
        get editable() { return editable; },
    };
}

// The page's bridge, before player.js looks for one.
const screenPreview = createPreviewHost();
window.khostScreen = screenPreview.bridge;
