'use strict';

// The settings search's matching (settings-search.js in KHost.UserInterface): which settings and
// sections a search keeps, and the line under the box. A plain script, so the harness loads it as
// the console does; the page part (hiding rows, opening sections) is checked in the running app.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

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
/// Colours, and settings elsewhere that only mention the marquee in passing.
const screen = [
    {
        title: 'Theme',
        units: [
            { names: 'Primary', notes: 'Marquee singers and divider.' },
            { names: 'Text', notes: 'Unsung words.' },
        ],
    },
    {
        title: 'Colours',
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
