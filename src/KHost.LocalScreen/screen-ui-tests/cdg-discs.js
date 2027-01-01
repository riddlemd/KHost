'use strict';

// Synthetic CD+G discs for the screen's CD+G picture tests (cdg-picture.js), built the way a real disc is
// drawn: a palette, a Memory Preset, then tile packets XOR-ing the difference onto what is already up,
// a page taking seconds of packets to draw. The words are blocky glyphs from a tiny font, outlined in
// black, so every pixel is a palette index with no in-between shades (a font rasterizer's antialiasing
// would leave stray indexes). A port of the #25 spike's make_cdg25.py, without its fonts.
//
// Generated in the test rather than committed: a 40-second disc is 288 KB.

const W = 300;
const H = 216;
const PPS = 300;

/// 16 colors, 4 bits a channel.
const CLUT = [
    [1, 2, 6], //   0 fill A: dark blue
    [15, 15, 15], // 1 white words
    [0, 0, 0], //   2 black outline
    [15, 9, 0], //  3 orange, sung
    [0, 0, 0], //   4 spare
    [15, 0, 0], //  5 title red
    [15, 15, 0], // 6 title yellow
    [0, 12, 15], // 7 title cyan
    [6, 0, 10], //  8 title purple
    [2, 10, 2], //  9 title green
    [0, 8, 0], //  10 a box behind the words
    [1, 2, 6], //  11 the SAME RGB as fill A, another index
    [8, 1, 2], //  12 fill B: maroon
    [8, 1, 2], //  13 the SAME RGB as fill B, another index
    [15, 15, 15], // 14
    [15, 15, 15], // 15
];

/// A 3x5 font, enough for the words the discs say.
const FONT = {
    A: ['010', '101', '111', '101', '101'], B: ['110', '101', '110', '101', '110'], C: ['011', '100', '100', '100', '011'],
    D: ['110', '101', '101', '101', '110'], E: ['111', '100', '110', '100', '111'], F: ['111', '100', '110', '100', '100'],
    G: ['011', '100', '101', '101', '011'], H: ['101', '101', '111', '101', '101'], I: ['111', '010', '010', '010', '111'],
    K: ['101', '101', '110', '101', '101'], L: ['100', '100', '100', '100', '111'], M: ['101', '111', '111', '101', '101'],
    N: ['110', '101', '101', '101', '101'], O: ['010', '101', '101', '101', '010'], R: ['110', '101', '110', '101', '101'],
    S: ['011', '100', '010', '001', '110'], T: ['111', '010', '010', '010', '010'], V: ['101', '101', '101', '101', '010'],
    W: ['101', '101', '111', '111', '101'], X: ['101', '101', '010', '101', '101'], Y: ['101', '101', '010', '010', '010'],
    ' ': ['000', '000', '000', '000', '000'],
};

const GLYPH_SCALE = 4;

function packet(instruction, data = []) {
    const out = new Uint8Array(24);
    out[0] = 0x09;
    out[1] = instruction;
    data.forEach((b, i) => { out[4 + i] = b & 0x3f; });
    return out;
}

function clutPackets(clut = CLUT) {
    const out = [];
    for (const [instruction, part] of [[30, clut.slice(0, 8)], [31, clut.slice(8)]]) {
        const d = [];
        for (const [r, g, b] of part) d.push(((r << 2) | (g >> 2)) & 0x3f, (((g & 3) << 4) | b) & 0x3f);
        out.push(packet(instruction, d));
    }
    return out;
}

function memoryPreset(index) {
    return Array.from({ length: 16 }, (_, repeat) => packet(1, [index, repeat]));
}

function borderPreset(index) {
    return [packet(2, [index])];
}

/// A picture as an array of rows of indexes.
function blank(index) {
    return Array.from({ length: H }, () => new Array(W).fill(index));
}

function rect(picture, x0, y0, x1, y1, index) {
    for (let y = Math.max(0, y0); y <= Math.min(H - 1, y1); y++) {
        for (let x = Math.max(0, x0); x <= Math.min(W - 1, x1); x++) picture[y][x] = index;
    }
    return picture;
}

/// Words centered on row `cy`, in `fg`, with a 2-pixel black outline.
function words(picture, lines) {
    for (const [cy, text, fg] of lines) {
        const width = text.length * 4 * GLYPH_SCALE - GLYPH_SCALE;
        const left = Math.round(W / 2 - width / 2);
        const top = Math.round(cy - (5 * GLYPH_SCALE) / 2);
        const ink = [];
        [...text].forEach((ch, n) => {
            const glyph = FONT[ch] || FONT[' '];
            glyph.forEach((row, gy) => [...row].forEach((bit, gx) => {
                if (bit === '1') {
                    const x = left + (n * 4 + gx) * GLYPH_SCALE;
                    const y = top + gy * GLYPH_SCALE;
                    ink.push([x, y]);
                }
            }));
        });
        for (const [x, y] of ink) rect(picture, x - 2, y - 2, x + GLYPH_SCALE + 1, y + GLYPH_SCALE + 1, 2);
        for (const [x, y] of ink) rect(picture, x, y, x + GLYPH_SCALE - 1, y + GLYPH_SCALE - 1, fg);
    }
    return picture;
}

/// Tracks what the disc has drawn, so tile packets XOR only the difference onto it.
class Screen {
    constructor(fill) { this.pix = blank(fill); }

    fill(index) { this.pix = blank(index); }

    /// XOR tile packets turning the screen into `target`, tile rows [from, to).
    drawTo(target, from = 0, to = 18) {
        const out = [];
        for (let tr = from; tr < to; tr++) {
            for (let tc = 0; tc < 50; tc++) {
                const diff = new Map();
                for (let y = 0; y < 12; y++) {
                    for (let x = 0; x < 6; x++) {
                        const a = this.pix[tr * 12 + y][tc * 6 + x];
                        const b = target[tr * 12 + y][tc * 6 + x];
                        if (a !== b) {
                            const key = a ^ b;
                            if (!diff.has(key)) diff.set(key, []);
                            diff.get(key).push([x, y]);
                        }
                    }
                }
                for (const [xor, points] of [...diff.entries()].sort((p, q) => p[0] - q[0])) {
                    const rows = new Array(12).fill(0);
                    for (const [x, y] of points) rows[y] |= 1 << (5 - x);
                    out.push(packet(38, [0, xor, tr, tc, ...rows]));
                }
                for (let y = 0; y < 12; y++) {
                    for (let x = 0; x < 6; x++) this.pix[tr * 12 + y][tc * 6 + x] = target[tr * 12 + y][tc * 6 + x];
                }
            }
        }
        return out;
    }
}

class Timeline {
    constructor() { this.packets = []; }

    /// Pads to `seconds`; a step that runs late just runs on, as a real disc's page would.
    at(seconds) {
        const n = Math.round(seconds * PPS);
        while (this.packets.length < n) this.packets.push(new Uint8Array(24));
    }

    add(packets) { this.packets.push(...packets); }

    get seconds() { return this.packets.length / PPS; }

    bytes(seconds) {
        this.at(seconds);
        const list = this.packets.slice(0, Math.round(seconds * PPS));
        const out = new Uint8Array(list.length * 24);
        list.forEach((p, i) => out.set(p, i * 24));
        return out;
    }
}

/// Rows y0..y1 with index `from` left of frac*W turned into `to`: a color wipe.
function wiped(picture, y0, y1, frac, from, to) {
    const out = picture.map((row) => row.slice());
    const xmax = Math.floor(W * frac);
    for (let y = y0; y < y1; y++) for (let x = 0; x < xmax; x++) if (out[y][x] === from) out[y][x] = to;
    return out;
}

function wipe(timeline, screen, base, y0, y1, t0, t1, steps = 10) {
    let target = base;
    for (let s = 1; s <= steps; s++) {
        timeline.at(t0 + ((t1 - t0) * s) / steps);
        target = wiped(base, y0, y1, s / steps, 1, 3);
        timeline.add(screen.drawTo(target, Math.floor(y0 / 12), Math.floor((y1 + 11) / 12)));
    }
    return target;
}

/// A full-screen picture: diagonal color bands over the whole inner area, a logo box and words.
function titleCard(fill) {
    const picture = blank(fill);
    for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) picture[y][x] = 5 + (Math.floor((x + y) / 24) % 4);
    rect(picture, 40, 60, 260, 156, 6);
    rect(picture, 44, 64, 256, 152, 9);
    return words(picture, [[92, 'KHOST', 6], [126, 'RECORDS', 1]]);
}

/// Where each case of the keying rules sits on the `allcases` disc, for the tests to point at.
const ALLCASES = {
    seconds: 40,
    // Drawn tile row by tile row from 0.2 s, held until the fill comes back at 9 s.
    titleCardFrom: 0.2,
    titleCardDrawnBy: 2.0,
    versesFrom: 9,
    // The box behind line 3 (index 10) and words in index 11, whose RGB is fill A's.
    box: { x0: 24, y0: 118, x1: 276, y1: 152 },
    sameRgbRow: 180,
    // Memory Preset to index 12 (and Border Preset 12): verse 2, with words in index 13 sharing its RGB.
    fillChangeAt: 24,
};

function makeAllCases() {
    const tl = new Timeline();
    const screen = new Screen(0);
    tl.add([...clutPackets(), ...memoryPreset(0), ...borderPreset(0)]);

    const card = titleCard(0);
    for (let r = 0; r < 18; r++) {
        tl.at(ALLCASES.titleCardFrom + r * 0.1);
        tl.add(screen.drawTo(card, r, r + 1));
    }

    tl.at(ALLCASES.versesFrom);
    tl.add(memoryPreset(0));
    screen.fill(0);
    const b = ALLCASES.box;
    const verse1 = words(rect(blank(0), b.x0, b.y0, b.x1, b.y1, 10), [
        [50, 'SING ALONG', 1], [90, 'WITH KHOST', 1], [135, 'BOXED LINE', 1], [ALLCASES.sameRgbRow, 'SAME RGB', 11],
    ]);
    tl.add(screen.drawTo(verse1));
    let current = wipe(tl, screen, verse1, 38, 62, 12, 15);
    current = wipe(tl, screen, current, 78, 102, 15, 18);

    tl.at(ALLCASES.fillChangeAt);
    tl.add([...memoryPreset(12), ...borderPreset(12)]);
    screen.fill(12);
    const verse2 = words(rect(blank(12), b.x0, b.y0, b.x1, b.y1, 10), [
        [50, 'NEW FILL', 1], [90, 'VERSE TWO', 1], [135, 'BOXED LINE', 1], [ALLCASES.sameRgbRow, 'SAME RGB', 13],
    ]);
    tl.add(screen.drawTo(verse2));
    current = wipe(tl, screen, verse2, 38, 62, 27, 30);
    wipe(tl, screen, current, 123, 147, 30, 33);

    return tl.bytes(ALLCASES.seconds);
}

/// What ffmpeg's decoder does beyond tiles: scrolls (preset and copy, coarse and fine), plain tile
/// blocks, a mid-song palette, a Border Preset whose second byte is set, and Define Transparent Color.
function makeScrolls() {
    const tl = new Timeline();
    const screen = new Screen(0);
    tl.add([...clutPackets(), ...memoryPreset(0), ...borderPreset(5)]);
    tl.add(screen.drawTo(words(blank(0), [[60, 'SCROLL ME', 1], [120, 'AND ME TOO', 3]])));

    tl.at(2);
    // Plain (not XOR) tiles: a checker in 7/8 at the top-left tiles.
    for (let tc = 1; tc < 6; tc++) tl.add([packet(6, [7, 8, 2, tc, 0x2a, 0x15, 0x2a, 0x15, 0x2a, 0x15, 0x2a, 0x15, 0x2a, 0x15, 0x2a, 0x15])]);

    // Scroll Preset: down a tile, then left a tile, filling with 4; Scroll Copy: up and right (wraps).
    tl.at(3); tl.add([packet(20, [4, 0x00, 0x10])]);
    tl.at(4); tl.add([packet(20, [4, 0x20, 0x00])]);
    tl.at(5); tl.add([packet(24, [0, 0x10, 0x20])]);
    // Fine offsets: 3 pixels across, 5 down, then back to none, with a tile drawn while offset.
    tl.at(6); tl.add([packet(24, [0, 0x03, 0x05])]);
    tl.add([packet(6, [9, 10, 8, 20, 0x3f, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x3f])]);
    tl.at(7); tl.add([packet(24, [0, 0x00, 0x00])]);
    // Both ways at once, copy.
    tl.at(8); tl.add([packet(24, [0, 0x21, 0x12])]);

    // A palette change mid-song, then a Border Preset with its second byte set (ffmpeg draws none).
    tl.at(9);
    const brighter = CLUT.map(([r, g, bl]) => [Math.min(15, r + 3), Math.min(15, g + 3), Math.min(15, bl + 3)]);
    tl.add(clutPackets(brighter));
    tl.add([packet(2, [6, 1])]);
    tl.at(10);
    tl.add([packet(2, [7, 0])]);

    // Define Transparent Color: index 1 half see-through, 3 fully; taken at the next palette load.
    tl.at(11);
    const levels = new Array(16).fill(0);
    levels[1] = 0x20;
    levels[3] = 0x3f;
    tl.add([packet(28, levels)]);
    tl.at(12);
    tl.add(clutPackets());

    return tl.bytes(14);
}

/// A page of words that is all but over when a title card starts on the next page, `gap` seconds later:
/// the card's look-ahead must not reach back across the Memory Preset between them.
function makeCardAfterWords(gap = 2) {
    const tl = new Timeline();
    const screen = new Screen(0);
    tl.add([...clutPackets(), ...memoryPreset(0), ...borderPreset(0)]);
    tl.add(screen.drawTo(words(blank(0), [[90, 'LAST LINE', 1]])));

    tl.at(3);
    tl.add(memoryPreset(0));
    screen.fill(0);
    tl.at(3 + gap);
    const card = titleCard(0);
    for (let r = 0; r < 18; r++) {
        tl.at(3 + gap + r * 0.1);
        tl.add(screen.drawTo(card, r, r + 1));
    }
    return tl.bytes(3 + gap + 6);
}

module.exports = {
    makeAllCases, makeScrolls, makeCardAfterWords, ALLCASES, CLUT, W, H, PPS,
    Timeline, Screen, packet, clutPackets, memoryPreset, borderPreset, blank, rect, words, titleCard,
};
