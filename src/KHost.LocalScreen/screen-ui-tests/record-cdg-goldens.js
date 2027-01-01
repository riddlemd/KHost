'use strict';

// Records what ffmpeg's own CD+G decoder (cdgraphics, the one every encoded CD+G goes through) draws
// for the synthetic discs, so cdg-picture.test.js can hold the page's decoder to it pixel for pixel.
//
//   node record-cdg-goldens.js            (ffmpeg on PATH, or FFMPEG=<path to ffmpeg>)
//
// Each golden is the picture after every packet before a moment: the 300x216 palette indexes (as a
// SHA-256, with a count per index so a failure says what moved) and the 16 colors (r, g, b, alpha).
// ffmpeg emits a frame per drawing packet, so the last frame before the moment is that picture.

const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const { execFileSync } = require('node:child_process');
const { makeAllCases, makeScrolls, PPS } = require('./cdg-discs.js');

/// The moments each disc is checked at: settled pictures, mid-draw, after each kind of instruction.
const MOMENTS = {
    allcases: [0.15, 1.05, 2.5, 8.9, 9.4, 13.5, 20, 24.2, 28.5, 39.9],
    scrolls: [1.5, 2.5, 3.5, 4.5, 5.5, 6.5, 7.5, 8.5, 9.5, 10.5, 11.5, 12.5, 13.9],
};

const DISCS = { allcases: makeAllCases, scrolls: makeScrolls };

function describe(index, palette) {
    const counts = new Array(16).fill(0);
    for (const c of index) counts[c]++;
    const colors = [];
    for (let i = 0; i < 16; i++) colors.push([...palette.subarray(i * 4, i * 4 + 4)].map((b) => b.toString(16).padStart(2, '0')).join(''));
    return { sha256: crypto.createHash('sha256').update(index).digest('hex'), counts, colors };
}

function main() {
    const ffmpeg = process.env.FFMPEG || 'ffmpeg';
    const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'khost-cdg-goldens-'));
    const goldens = { ffmpeg: execFileSync(ffmpeg, ['-version'], { encoding: 'utf8' }).split('\n')[0].trim(), discs: {} };

    try {
        for (const [name, make] of Object.entries(DISCS)) {
            const disc = path.join(scratch, `${name}.cdg`);
            fs.writeFileSync(disc, make());
            goldens.discs[name] = {};

            for (const moment of MOMENTS[name]) {
                const last = path.join(scratch, `${name}-${moment}.raw`);
                execFileSync(ffmpeg, [
                    '-hide_banner', '-loglevel', 'error', '-i', disc,
                    '-vf', `select=lt(t\\,${moment})`, '-fps_mode', 'passthrough',
                    '-c:v', 'rawvideo', '-pix_fmt', 'pal8', '-f', 'image2', '-update', '1', '-y', last,
                ]);

                // pal8: the indexes, then 256 palette entries as native-endian ARGB words (b, g, r, a).
                const raw = fs.readFileSync(last);
                const index = raw.subarray(0, 300 * 216);
                const palette = new Uint8Array(64);
                for (let i = 0; i < 16; i++) {
                    const o = 300 * 216 + i * 4;
                    palette.set([raw[o + 2], raw[o + 1], raw[o], raw[o + 3]], i * 4);
                }

                goldens.discs[name][String(moment)] = { packets: Math.round(moment * PPS), ...describe(index, palette) };
                console.log(`${name} @ ${moment}s recorded`);
            }
        }
    } finally {
        fs.rmSync(scratch, { recursive: true, force: true });
    }

    const out = path.join(__dirname, 'golden', 'cdg-ffmpeg.json');
    fs.writeFileSync(out, JSON.stringify(goldens, null, 2) + '\n');
    console.log(`wrote ${out}`);
}

if (require.main === module) main();

module.exports = { describe, MOMENTS };
