'use strict';

// The settings search's matching (settings-search.js in KHost.UserInterface): which settings and
// sections a search keeps, and the line under the box. A plain script, so the harness loads it as
// the console does; the page part (hiding rows, opening sections) is checked in the running app.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createFakeDom } = require('./fake-dom.js');

const scriptPath = path.resolve(__dirname, '..', '..', 'KHost.UserInterface', 'wwwroot', 'js', 'settings-search.js');

function load() {
    const root = {};
    vm.runInNewContext(fs.readFileSync(scriptPath, 'utf8'), { window: root, globalThis: root });
    return root.KHostSettingsSearch;
}

const search = load();

/// Two sections as the venue dialog has them: names and descriptions, nothing of the page.
const model = [
    {
        title: 'Break music',
        units: [
            { names: "During a singer's song", notes: 'What break music does while someone sings.' },
            { names: 'Singer break crossfade', notes: 'Break music fades in under the end of the song.' },
        ],
    },
    {
        title: 'Queue behavior',
        units: [
            { names: 'Remove singers with no songs after', notes: 'Counted from when they run out.' },
            { names: 'Remove singers who never sang', notes: 'Keeps anyone with a tip.' },
            { names: 'Songs a singer may have queued', notes: '0 is no limit.' },
        ],
    },
];

test('an empty or blank search keeps everything (no result)', () => {
    assert.equal(search.filter(model, ''), null);
    assert.equal(search.filter(model, '   '), null);
    assert.equal(search.summary(null, ''), '');
});

test('a setting matches on its name, ignoring case', () => {
    const result = search.filter(model, 'CROSSFADE');

    assert.deepEqual(result.sections.map((s) => s.units), [[false, true], [false, false, false]]);
    assert.deepEqual(result.sections.map((s) => s.shown), [true, false]);
    assert.equal(search.summary(result, 'CROSSFADE'), '1 setting in 1 section');
});

test('a setting matches on its description too', () => {
    const result = search.filter(model, 'tip');

    assert.deepEqual(result.sections[1].units, [false, true, false]);
});

test('every word must be found, in any order', () => {
    assert.deepEqual(search.filter(model, 'singers never').sections[1].units, [false, true, false]);
    assert.equal(search.filter(model, 'crossfade never').shown, 0);
});

test("a word is matched by its stem: remove finds removing, fades finds fade", () => {
    const stems = [search.stem('remove'), search.stem('fades'), search.stem('singing'), search.stem('tip')];

    assert.deepEqual(stems, ['remov', 'fad', 'sing', 'tip']);
    assert.equal(search.filter([{ title: 'Interface', units: [{ names: 'Ask before removing a singer', notes: '' }] }], 'remove').shown, 1);
});

test("a section's own name keeps the whole section", () => {
    const result = search.filter(model, 'queue behavior');

    assert.deepEqual(result.sections[1].units, [true, true, true]);
    assert.equal(search.summary(result, 'queue behavior'), '3 settings in 1 section');
});

/// The screen area as Edit Venue has it: a section named Marquee, a group named Marquee inside
/// Colors, and settings elsewhere that only mention the marquee in passing.
const screen = [
    {
        title: 'Theme',
        units: [
            { names: 'Primary', notes: 'Marquee singers and divider.' },
            { names: 'Text', notes: 'Unsung words.' },
        ],
    },
    {
        title: 'Colors',
        units: [
            { group: 'Lyrics', names: 'Sung words', notes: '' },
            { group: 'Marquee', names: 'Background opacity', notes: '' },
            { group: 'Marquee', names: 'Text color', notes: '' },
        ],
    },
    { title: 'Layout', units: [{ names: 'Show draft on screen Marquee Lyrics QR code', notes: '' }] },
    {
        title: 'Marquee',
        units: [
            { group: 'Content', names: 'Message', notes: '' },
            { group: 'Look', names: 'Scroll speed', notes: '' },
        ],
    },
];

test("a section or group the search names shows whole; settings that only mention it don't", () => {
    const result = search.filter(screen, 'marquee');

    assert.deepEqual(result.sections.map((s) => s.units), [[false, false], [false, true, true], [false], [true, true]]);
    assert.equal(search.summary(result, 'marquee'), '4 settings in 2 sections');
});

test('a group the search names shows alone, even with no section of that name', () => {
    const result = search.filter(screen, 'lyrics');

    assert.deepEqual(result.sections.map((s) => s.units), [[false, false], [true, false, false], [false], [false, false]]);
});

test("a group's name counts toward its settings when no section or group is named outright", () => {
    const result = search.filter(screen, 'marquee opacity');

    assert.deepEqual(result.sections.map((s) => s.units), [[false, false], [false, true, false], [false], [false, false]]);
});

test('a word in a section name and a word in a setting narrow it down together', () => {
    assert.deepEqual(search.filter(screen, 'marquee speed').sections[3].units, [false, true]);
});

test('matches across sections are counted together', () => {
    assert.equal(search.summary(search.filter(model, 'singer'), 'singer'), '5 settings in 2 sections');
});

test('no match says so, quoting what was typed', () => {
    const result = search.filter(model, ' zzz ');

    assert.equal(result.shown, 0);
    assert.equal(search.summary(result, ' zzz '), 'No settings match “zzz”');
});

test('curly and straight quotes match each other', () => {
    assert.equal(search.filter(model, 'singer’s').shown, 1);
});

/// A dialog opened from inside another (Edit Venue's "Edit singer queue rotation strategy") is drawn
/// inside it, so its sections sit inside the outer dialog's settings. The outer search must leave
/// them alone: it hid the inner dialog's Mode section and the rows that didn't match.
test('a search covers its own dialog, not one opened inside it', () => {
    const { element } = createFakeDom();
    const nest = (parent, className) => { const el = element(); el.className = className; parent.appendChild(el); return el; };
    const venue = element(); venue.className = 'kh-dialog kh-venue-edit-dialog';
    const box = nest(venue, 'kh-settings-search');
    const form = nest(venue, 'kh-venue-settings');
    const own = nest(form, 'kh-venue-settings__section');
    const rotation = nest(nest(form, 'kh-scrim'), 'kh-dialog kh-singer-queue-dialog');
    const inner = nest(rotation, 'kh-venue-settings__section');

    assert.equal(search.ownedBy(box, own), true);
    assert.equal(search.ownedBy(box, inner), false);
});

test('on a page with no dialog (App Settings), everything on it is the search\'s own', () => {
    const { element } = createFakeDom();
    const page = element(); page.className = 'kh-app-settings';
    const box = element(); box.className = 'kh-settings-search'; page.appendChild(box);
    const panel = element(); panel.className = 'kh-app-settings__panel'; page.appendChild(panel);

    assert.equal(search.ownedBy(box, panel), true);
});

// ---- Moving around while searching: the area buttons and jump links down the left ----
// The rule is pinned here; that the page then lands there (a hidden section has no box to scroll
// to until the search is cleared) only a browser shows.

test('with no search, an area button shows the area from its top', () => {
    assert.equal(search.areaLanding(false, true), 'top');
    assert.equal(search.areaLanding(false, false), 'top');
});

test('while searching, an area button goes to that area\'s first match, under its title', () => {
    assert.equal(search.areaLanding(true, true), 'area');
});

test('while searching, an area with no match clears the search, then shows it from its top', () => {
    assert.equal(search.areaLanding(true, false), 'clear');
});

test('a jump to a section the search left showing goes straight there', () => {
    assert.equal(search.jumpLanding(true, true), 'section');
    assert.equal(search.jumpLanding(false, true), 'section');
});

test('a jump to a section the search hid clears the search first, then goes there', () => {
    assert.equal(search.jumpLanding(true, false), 'clear');
});
