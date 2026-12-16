// Settings search for App Settings and Edit Venue (SettingsSearch.razor renders the box). Runs in the
// page so typing never crosses the circuit: it hides the rows that don't match, hides sections left
// with none, shows every Edit Venue area that has a match (not just the one picked), and highlights
// the words.
//
// A section or group the search names (every word in its name: "marquee") shows whole, and then
// settings elsewhere that only mention it are left out. Otherwise a setting matches when every
// word typed is found in its section's or group's name, its own name or its description (a word
// by its stem, so "remove" finds "removing"). What isn't on the page isn't searched: a row hidden
// because its feature is off stays hidden.
//
// Rows are hidden with an attribute Blazor does not own (data-kh-search-hidden), so a re-render
// leaves it alone, and a change to the page while searching (a section filling in, a host picked)
// runs the search again. Highlights use the CSS Custom Highlight API, which adds nothing to the page.
//
// The area buttons and jump links down the left land through here too (showArea, jumpTo), since
// where they land depends on what the search left showing.
(function (root) {
    'use strict';

    const HIDDEN = 'data-kh-search-hidden';
    // On the content while a search filters it: Edit Venue shows every area, not just the one picked.
    const SEARCHING = 'data-kh-searching';
    const HIGHLIGHT = 'kh-settings-search';

    // What each page is made of. "scope" is found from the box outward, "content" inside it.
    const PROFILES = {
        app: {
            scope: '.kh-app-settings',
            content: '.kh-app-settings__grid',
            section: '.kh-app-settings__panel',
            // In the panel's card header.
            title: ':scope > .kh-card__header .kh-card__title',
            rows: (section) => appRows(section),
            // While searching every area shows, under its title; one left with no match is hidden.
            areas: '.kh-app-settings__area',
            // The page scrolls as a whole: the shell around settings pages.
            scroller: '.kh-shell',
            hideWhileSearching: [],
        },
        venue: {
            scope: '.kh-dialog',
            content: 'form.kh-venue-settings',
            section: '.kh-venue-settings__section',
            // Its own title only, never a group's or a nested section's further in.
            title: ':scope > .kh-venue-settings__section-title',
            rows: (section) => venueRows(section),
            // While searching every area shows, under its title; one left with no match is hidden.
            areas: '.kh-venue-area',
            scroller: '.kh-venue-edit-dialog__pane',
            // The venue's name and Enabled box are not settings anyone searches for.
            hideWhileSearching: ['.kh-venue-settings__section--head'],
        },
    };

    const NAMES = '.kh-form-label, .kh-form-check-label, .kh-app-settings__labelled, .kh-venue-settings-group__title';
    const NOTES = '.kh-note';
    // Never read as a setting's name: its description, "takes effect…", a host's tag or count, choices.
    const SKIP = '.kh-note, .kh-app-settings__apply, .kh-host-tag, .kh-venue-settings__host-count, select, option, script, style';
    const VENUE_ROW = '.kh-venue-settings__row, .kh-venue-settings__field';

    // ---- Matching: plain data in, plain data out (screen-ui-tests/console-settings-search.test.js) ----

    function normalize(text) {
        return String(text || '').toLowerCase().replace(/[‘’]/g, "'").replace(/[“”]/g, '"').replace(/\s+/g, ' ').trim();
    }

    /// "remove" finds "removing", "fades" finds "fade". Short words are kept whole.
    function stem(word) {
        return word.length > 4 ? word.replace(/(ing|ed|es|s|e)$/, '') : word;
    }

    function words(query) {
        return normalize(query).split(' ').filter(Boolean).map(stem);
    }

    /// model: [{ title, units: [{ group?, names, notes }] }]. Null for an empty search: everything shows.
    function filter(model, query) {
        const wanted = words(query);
        if (!wanted.length) return null;

        const names = (text) => { const t = normalize(text); return t.length > 0 && wanted.every((word) => t.includes(word)); };
        // Named outright: then only what is named shows, not every setting mentioning the word.
        const named = model.some((section) => names(section.title) || section.units.some((unit) => names(unit.group)));

        let shown = 0;
        let sectionCount = 0;
        const sections = model.map((section) => {
            const title = normalize(section.title);
            const units = section.units.map((unit) => {
                if (named) return names(section.title) || names(unit.group);
                const haystack = `${title} ${normalize(unit.group)} ${normalize(unit.names)} ${normalize(unit.notes)}`;
                return wanted.every((word) => haystack.includes(word));
            });
            const count = units.filter(Boolean).length;
            shown += count;
            if (count) sectionCount++;
            return { units, shown: count > 0 };
        });

        return { sections, shown, sectionCount, words: wanted };
    }

    function summary(result, query) {
        if (!result) return '';
        if (!result.shown) return `No settings match “${String(query).trim()}”`;
        return `${result.shown} setting${result.shown === 1 ? '' : 's'} in ${result.sectionCount} section${result.sectionCount === 1 ? '' : 's'}`;
    }

    // ---- Moving around while searching (pure; console-settings-search.test.js) ----
    // A search shows every area with a match, under its title, so the rail can't just show the area
    // picked and scroll to the top; and a section the search hid has no box to scroll to.

    /// Where an area button lands: 'top' of the area shown alone (no search), the 'area' (its title,
    /// its first match under it) among the others while searching, or 'clear' the search first when
    /// it left nothing in that area, then its top.
    function areaLanding(searching, areaShown) {
        if (!searching) return 'top';
        return areaShown ? 'area' : 'clear';
    }

    /// Where a jump link lands: the 'section', or 'clear' the search first when it hid that section.
    function jumpLanding(searching, sectionShown) {
        return searching && !sectionShown ? 'clear' : 'section';
    }

    // ---- The page ----

    /// Text of a subtree without the parts that are not a setting's name.
    function textOf(node) {
        if (!node) return '';
        if (node.nodeType === 3) return node.textContent;
        if (node.nodeType !== 1 || node.matches(SKIP)) return '';
        let text = '';
        for (const child of node.childNodes) text += ' ' + textOf(child);
        return text;
    }

    /// App Settings: a panel's rows are its body's children; a description belongs to the row above.
    function appRows(section) {
        const body = section.querySelector('.kh-card__body');
        const rows = [];
        for (const child of body ? body.children : []) {
            if (child.classList.contains('kh-app-settings__description') && rows.length) rows[rows.length - 1].push(child);
            else rows.push([child]);
        }
        return rows;
    }

    /// Edit Venue: the row and field elements, outermost only; anything else in a section (a button
    /// row, a picture picker) is a row of its own. A group's heading is not a row.
    function venueRows(section) {
        const rows = [];
        const walk = (node) => {
            for (const child of node.children) {
                if (child.matches('.kh-venue-settings__section-title, .kh-venue-settings-group__head')) continue;
                if (child.matches(VENUE_ROW)) rows.push([child]);
                else if (child.querySelector(VENUE_ROW)) walk(child);
                else rows.push([child]);
            }
        };
        walk(section);
        return rows;
    }

    function index(profile, content, owns) {
        return [...content.querySelectorAll(profile.section)].filter(owns).map((el) => {
            const titleEl = el.querySelector(profile.title);
            const units = profile.rows(el).map((els) => {
                const nameEls = els.flatMap((e) => (e.matches(NAMES) ? [e] : [...e.querySelectorAll(NAMES)]));
                // A row with no label of its own (a button) is known by what it says.
                const names = nameEls.length ? nameEls.map(textOf).join(' ') : els.map(textOf).join(' ');
                const notes = els.map((e) => [...e.querySelectorAll(NOTES)].map((n) => n.textContent).join(' ')
                    + (e.classList.contains('kh-app-settings__description') ? ' ' + e.textContent : '')).join(' ');
                // The group a row sits in (Colors › Marquee) names it as its section does.
                const groupTitle = els[0].closest('.kh-venue-settings-group')?.querySelector('.kh-venue-settings-group__title');
                return { els, nameEls: nameEls.length ? nameEls : els, group: groupTitle ? groupTitle.textContent : '', names, notes };
            });
            return { el, titleEl, title: textOf(titleEl), units };
        });
    }

    const controllers = new Set();

    function redrawHighlights() {
        if (!root.CSS || !root.CSS.highlights || typeof root.Highlight !== 'function') return;
        const ranges = [...controllers].flatMap((c) => c.ranges);
        if (ranges.length) root.CSS.highlights.set(HIGHLIGHT, new root.Highlight(...ranges));
        else root.CSS.highlights.delete(HIGHLIGHT);
    }

    /// Ranges over each matched word in a name, to the end of the word ("remov" lights "removing").
    function rangesIn(el, wanted) {
        const doc = el.ownerDocument;
        const pattern = new RegExp(`(${wanted.map((w) => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|')})[\\w']*`, 'gi');
        const walker = doc.createTreeWalker(el, 4, {
            acceptNode: (n) => (n.parentElement && n.parentElement.closest(SKIP) ? 2 : 1),
        });
        const ranges = [];
        while (walker.nextNode()) {
            const node = walker.currentNode;
            pattern.lastIndex = 0;
            for (let m = pattern.exec(node.textContent); m; m = pattern.exec(node.textContent)) {
                const range = doc.createRange();
                range.setStart(node, m.index);
                range.setEnd(node, m.index + m[0].length);
                ranges.push(range);
            }
        }
        return ranges;
    }

    /// Whether el is part of what box searches: in the same dialog (or, on a page, in none). A dialog
    /// opened from inside another (Edit Venue's queue rotation) is drawn inside it, and its settings
    /// are not the outer search's to hide or count.
    function ownedBy(box, el) {
        return el.closest('.kh-dialog') === box.closest('.kh-dialog');
    }

    function setHidden(el, hidden) {
        if (hidden) el.setAttribute(HIDDEN, '');
        else el.removeAttribute(HIDDEN);
    }

    function attach(box, profileName) {
        const profile = PROFILES[profileName];
        const input = box.querySelector('input');
        const clear = box.querySelector('.kh-settings-search__clear');
        const count = box.querySelector('.kh-settings-search__count');
        const doc = box.ownerDocument;
        const scope = () => box.closest(profile.scope);
        const content = () => scope() && scope().querySelector(profile.content);

        const owns = (el) => ownedBy(box, el);

        const controller = { ranges: [], box, clear: () => clearSearch() };
        controllers.add(controller);

        function restore(sections) {
            for (const s of sections) {
                setHidden(s.el, false);
                for (const u of s.units) for (const e of u.els) setHidden(e, false);
            }
            const area = scope();
            if (area) for (const el of area.querySelectorAll(`[${HIDDEN}]`)) setHidden(el, false);
            const shown = content();
            if (shown) shown.removeAttribute(SEARCHING);
        }

        let running = false;
        function run() {
            const area = content();
            if (!area) return;
            running = true;
            try {
                const sections = index(profile, area, owns);
                const result = filter(sections, input.value);
                box.classList.toggle('kh-settings-search--active', input.value.length > 0);
                controller.ranges = [];

                if (!result) {
                    restore(sections);
                    count.textContent = '';
                    redrawHighlights();
                    return;
                }

                sections.forEach((s, i) => {
                    const r = result.sections[i];
                    s.units.forEach((u, j) => {
                        for (const e of u.els) setHidden(e, !r.units[j]);
                        if (r.units[j]) for (const n of u.nameEls) controller.ranges.push(...rangesIn(n, result.words));
                    });
                    // A group whose rows all went keeps no empty heading behind.
                    for (const group of s.el.querySelectorAll('.kh-venue-settings-group')) {
                        const rows = group.querySelector('.kh-venue-settings-group__rows');
                        const kids = rows ? [...rows.children] : [];
                        setHidden(group, kids.length > 0 && kids.every((k) => k.hasAttribute(HIDDEN)));
                    }
                    setHidden(s.el, !r.shown);
                    if (r.shown && s.titleEl) controller.ranges.push(...rangesIn(s.titleEl, result.words));
                });

                if (profile.areas) {
                    area.setAttribute(SEARCHING, '');
                    for (const a of area.querySelectorAll(profile.areas)) {
                        const inside = [...a.querySelectorAll(profile.section)].filter(owns);
                        setHidden(a, inside.length > 0 && inside.every((el) => el.hasAttribute(HIDDEN)));
                    }
                }

                for (const selector of profile.hideWhileSearching)
                    for (const el of scope().querySelectorAll(selector)) if (owns(el)) setHidden(el, true);

                count.textContent = summary(result, input.value);
                redrawHighlights();
            } finally {
                running = false;
            }
        }

        // A section filling in or a host picked while searching: search the page as it is now.
        let queued = false;
        const observer = new root.MutationObserver(() => {
            if (running || queued || !input.value) return;
            queued = true;
            root.requestAnimationFrame(() => { queued = false; run(); });
        });
        const watched = content();
        if (watched) observer.observe(watched, { childList: true, subtree: true, characterData: true });

        function clearSearch() {
            input.value = '';
            run();
        }

        // A new search starts from the top of what it found, not wherever the area was scrolled to.
        const onInput = () => {
            run();
            const scroller = profile.scroller && (box.closest(profile.scroller) || (scope() && scope().querySelector(profile.scroller)));
            if (scroller) scroller.scrollTop = 0;
        };
        // Esc empties the box first; on an empty box it closes the dialog, as it does anywhere.
        const onKeyDown = (event) => {
            if (event.key !== 'Escape' || !input.value) return;
            event.preventDefault();
            event.stopPropagation();
            clearSearch();
        };
        const onClear = () => { clearSearch(); input.focus(); };

        // Ctrl/Cmd+F: to the box of whatever is in front, the dialog on top or else the page.
        const onDocumentKey = (event) => {
            if (!(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) return;
            if (String(event.key).toLowerCase() !== 'f') return;
            const dialogs = doc.querySelectorAll('.kh-dialog');
            const front = dialogs.length ? dialogs[dialogs.length - 1].contains(box) : !doc.querySelector('.kh-scrim');
            if (!front || !box.isConnected) return;
            event.preventDefault();
            input.focus();
            input.select();
        };

        input.addEventListener('input', onInput);
        input.addEventListener('keydown', onKeyDown);
        clear.addEventListener('click', onClear);
        doc.addEventListener('keydown', onDocumentKey);

        return {
            detach() {
                observer.disconnect();
                input.removeEventListener('input', onInput);
                input.removeEventListener('keydown', onKeyDown);
                clear.removeEventListener('click', onClear);
                doc.removeEventListener('keydown', onDocumentKey);
                const area = content();
                if (area) restore(index(profile, area, owns));
                controllers.delete(controller);
                redrawHighlights();
            },
        };
    }

    /// Whether a search is filtering the settings el sits in.
    function searchingAround(el) {
        return !!el.closest(`[${SEARCHING}]`);
    }

    /// Empties the search whose settings hold el (the one in its dialog, or the page's).
    function clearAround(el) {
        for (const c of controllers)
            if (c.box.isConnected && ownedBy(c.box, el)) c.clear();
    }

    /// An area button (Blazor has just picked the area): see areaLanding.
    function showArea(scrollerSelector, areaSelector) {
        const doc = root.document;
        const scroller = doc.querySelector(scrollerSelector);
        const area = doc.querySelector(areaSelector);
        const landing = area ? areaLanding(searchingAround(area), !area.hasAttribute(HIDDEN)) : 'top';
        if (landing === 'clear') clearAround(area);
        if (landing === 'area') area.scrollIntoView({ block: 'start' });
        else if (scroller) scroller.scrollTop = 0;
    }

    /// A jump link: see jumpLanding. The section's title comes to the top.
    function jumpTo(selector) {
        const section = root.document.querySelector(selector);
        if (!section) return;
        if (jumpLanding(searchingAround(section), !section.closest(`[${HIDDEN}]`)) === 'clear') clearAround(section);
        section.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }

    root.KHostSettingsSearch = { attach, filter, summary, stem, normalize, ownedBy, areaLanding, jumpLanding, showArea, jumpTo };
})(typeof window !== 'undefined' ? window : globalThis);
