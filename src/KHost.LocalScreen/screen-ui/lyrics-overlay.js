// Draws a song's words over whatever is playing, from timing the host sent with the load.
//
// The audio is not this file's business. It arrives as an ordinary HLS stream like every other
// song, mixed and pitched and stretched by ffmpeg, and the words follow the element playing it —
// so there is one clock in the room and the overlay cannot drift away from the sound.
//
// Fidelity note, because it will matter to whoever compares this against a rendered mp4: a
// renderer shapes with HarfBuzz per word and draws positioned glyph runs, recovering each syllable
// from cluster indices. Canvas2D has no positioned-glyph-run primitive, so this measures and lays
// out per syllable with fillText. Kerning across a syllable boundary is therefore the browser's
// rather than HarfBuzz's, and a script needing joins or reordering will not match.

/// The frame a timing with no size of its own is laid out in, in its units. The burn-in painter
/// (TimedLyricsPainter) falls back to the same. Every screen script shares it.
const DEFAULT_FRAME = Object.freeze({ width: 640, height: 360 });

/// A rounded rectangle as the current path of `ctx`, with corners of radius `r` as given: a caller
/// whose box may be smaller than two corners clamps `r` itself. The lyric bars draw with it too.
function canvasRoundedRect(ctx, x, y, w, h, r) {
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.arcTo(x + w, y, x + w, y + h, r);
    ctx.arcTo(x + w, y + h, x, y + h, r);
    ctx.arcTo(x, y + h, x, y, r);
    ctx.arcTo(x, y, x + w, y, r);
    ctx.closePath();
}

/// `clock` answers the song position in seconds, or null when nothing is playing.
function createLyricsOverlay(canvas, clock) {
    const ctx2d = canvas.getContext('2d');
    let lyrics = null;
    let scale = 1;
    let offsetX = 0;
    let offsetY = 0;
    let frame = 0;

    // True once the canvas has been wiped with nothing holding the song since: between singers the
    // loop keeps watching the clock but neither measures nor wipes the canvas every frame.
    let blank = false;

    // How long a count-in takes to clear once a page arrives inside its window. A timing brings
    // the next page up a beat before the gap ends, often over the bar's own spot.
    const HANDOVER_SECONDS = 0.5;

    function css(color, fallback) {
        return color ? `rgb(${color.r},${color.g},${color.b})` : fallback;
    }

    // The venue's colors for what a timing leaves unset and for the edge round every word; the
    // page's own where the venue gives none.
    const OWN_COLORS = { sung: '#8558fa', unsung: '#ffffff', outline: '#000000' };
    let colors = { ...OWN_COLORS };

    function rgba(hex, alpha) {
        const n = parseInt(hex.slice(1), 16);
        return `rgba(${(n >> 16) & 255},${(n >> 8) & 255},${n & 255},${alpha})`;
    }

    // The venue's colors as drawn, made once per change rather than once per syllable; a page's
    // own colors are kept against colorsVersion, since a page falls back to these.
    let outlineInk = rgba(colors.outline, 0.85);
    let unsungFaint = rgba(colors.unsung, 0.12);
    let colorsVersion = 0;

    // Fonts and widths per page, measured once per scale: measureText is the dearest call a frame
    // would make, and the lead-in dots would make it for every syllable before their target.
    const layouts = new WeakMap();

    function pageLayout(page) {
        let layout = layouts.get(page);
        if (!layout || layout.scale !== scale) {
            const lines = page.lines || [];
            const boxes = lineBoxes(lines);
            layout = { scale, boxes, lines: lines.map((line, i) => lineLayout(line, boxes[i])), colorsVersion: -1 };
            layouts.set(page, layout);
        }
        if (layout.colorsVersion !== colorsVersion) {
            layout.sung = css(page.active, colors.sung);
            layout.unsung = css(page.inactive, colors.unsung);
            layout.colorsVersion = colorsVersion;
        }
        return layout;
    }

    // LyricAlignment's numbers, as the host sends them.
    const ALIGN_CENTER = 1;
    const ALIGN_END = 2;

    /// How far across what its box has to spare a line starts, from the left: 0 against the left
    /// edge, 1 against the right. Start and End are read in the song's direction, so right to left
    /// mirrors them: a line at its start sits against its box's right edge, where its lead-in
    /// arrives. A value added after this page was written is drawn as Start.
    function alongTheSpare(line) {
        const along = line.alignment === ALIGN_CENTER ? 0.5 : line.alignment === ALIGN_END ? 1 : 0;
        return lyrics.isRightToLeft ? 1 - along : along;
    }

    /// One line's font, each syllable's width at it, the line's drawn width and how far in from its
    /// box's left edge it starts, and the ink box of the syllable its lead-in dots sit over.
    function lineLayout(line, box) {
        const syllables = line.syllables || [];
        const h = box.height * scale;
        const boxWidth = box.width * scale;

        // Height alone decides the size a renderer draws this at, because the box was authored
        // against the font that renderer shapes with. This draws in whatever sans-serif the web
        // view has, which is wider, so a line that just fits there can run off the screen here —
        // and whether it shows depends on the window's shape, which makes it look intermittent.
        // The box is the width the format promised the line would keep, so hold it to that.
        let fontSize = h * 0.82;
        let font = `600 ${fontSize.toFixed(2)}px sans-serif`;
        ctx2d.font = font;

        let widths = syllables.map((syl) => (syl.text ? ctx2d.measureText(syl.text).width : 0));
        let measured = 0;
        for (let i = 0; i < syllables.length; i++) if (syllables[i].text) measured += widths[i];

        if (measured > boxWidth && boxWidth > 0) {
            fontSize *= boxWidth / measured;
            font = `600 ${fontSize.toFixed(2)}px sans-serif`;
            ctx2d.font = font;
            widths = syllables.map((syl) => (syl.text ? ctx2d.measureText(syl.text).width : 0));
        }

        // Measured again after any shrink: the words as drawn, which is what sits in the box.
        let width = 0;
        for (let i = 0; i < syllables.length; i++) if (syllables[i].text) width += widths[i];

        // From the box's left edge to the words': placed by the line's alignment in what the box
        // has to spare once the line is sized. The host's painter places it so.
        const inset = Math.max(0, boxWidth - width) * alongTheSpare(line);

        let ink = null;
        const index = (line.leadIn && line.leadIn.arriveAtSyllable) || 0;
        const target = syllables[index];
        if (index > 0 && target && target.text) {
            const lead = target.text.startsWith(' ') ? ctx2d.measureText(' ').width : 0;
            ink = { index, lead, width: ctx2d.measureText(target.text.replace(/^\s+/, '')).width };
        }

        return { fontSize, font, widths, width, inset, ink };
    }

    function visiblePages(t) {
        const out = [];
        for (const page of lyrics.pages || []) {
            if (t >= page.showFromSeconds && t <= page.showUntilSeconds) out.push(page);
        }
        return out;
    }

    /// Linear, clamped to 0..1: where t sits between two song positions.
    function progress(t, from, to) {
        return to <= from ? (t >= from ? 1 : 0) : Math.max(0, Math.min(1, (t - from) / (to - from)));
    }

    function roundedRect(x, y, w, h, r) {
        canvasRoundedRect(ctx2d, x, y, w, h, r);
    }

    /// When the first page to arrive inside a count-in's window shows, or null when none does.
    /// A page landing exactly as the bar ends counts: a lead-in's bar is built to end on its page.
    function handoverAt(countIn) {
        let at = null;
        for (const page of lyrics.pages || []) {
            const from = page.showFromSeconds;
            if (from > countIn.startSeconds && from <= countIn.endSeconds && (at === null || from < at)) at = from;
        }
        return at;
    }

    /// The bar across a gap: filled left to right, eased in and out over one step, with the last
    /// `steps` steps counted down over it as n, n-1 … 1. It gives way to the next page as that page
    /// arrives, whose lead-in is the cue from then on, so the fill and the count run to that moment.
    function drawCountIn(countIn, t) {
        const box = countIn.position;
        if (!box || t < countIn.startSeconds || t >= countIn.endSeconds) return;

        const handover = handoverAt(countIn);
        // Counted to the page rather than the first word: the bar is gone by then, so a count to the
        // word would never show its 1. The host's painter counts by the same rule.
        const countTo = handover === null ? countIn.endSeconds : handover;
        // Gone by the time the page shows, not after: a singer pre-reads the first line as it lands.
        const leaving = handover === null ? 1 : 1 - progress(t, handover - HANDOVER_SECONDS, handover);
        if (leaving <= 0) return;

        const step = countIn.stepSeconds || 0;
        // Eased out over a step only when no page takes over: a handover is its own exit, and a
        // step-long ease on top dims the last of the fill the room is counting down to.
        const easeOut = handover === null ? (countIn.endSeconds - t) / step : 1;
        const alpha = Math.min(leaving, step > 0
            ? Math.min(1, (t - countIn.startSeconds) / step, easeOut)
            : 1);
        const x = offsetX + box.x * scale;
        const y = offsetY + box.y * scale;
        const w = box.width * scale;
        const h = box.height * scale;
        const fill = progress(t, countIn.startSeconds, countTo);

        ctx2d.save();
        ctx2d.globalAlpha = alpha;
        roundedRect(x, y, w, h, 4 * scale);
        ctx2d.fillStyle = css(countIn.inactive, colors.unsung);
        ctx2d.fill();

        ctx2d.save();
        ctx2d.clip();
        ctx2d.fillStyle = css(countIn.active, colors.sung);
        ctx2d.fillRect(x, y, w * fill, h);
        ctx2d.restore();

        if (countIn.borderWidth > 0) {
            ctx2d.lineWidth = countIn.borderWidth * scale;
            ctx2d.strokeStyle = css(countIn.border, colors.outline);
            ctx2d.stroke();
        }
        ctx2d.restore();

        // The countdown is not eased with the bar: the last number is the one that must be read.
        // It still leaves with the handover, or its digits land on the page's first line.
        const steps = countIn.steps || 0;
        if (step <= 0 || steps <= 0 || t < countTo - steps * step) return;

        const n = Math.min(steps, Math.floor((countTo - t) / step) + 1);
        const fontSize = h * 1.6;
        ctx2d.save();
        ctx2d.globalAlpha = leaving;
        ctx2d.font = `800 ${fontSize.toFixed(2)}px sans-serif`;
        ctx2d.textAlign = 'center';
        ctx2d.textBaseline = 'alphabetic';
        ctx2d.lineWidth = Math.max(2, fontSize * 0.06);
        ctx2d.lineJoin = 'round';
        ctx2d.strokeStyle = outlineInk;
        ctx2d.strokeText(String(n), x + w / 2, y + h * 1.25);
        ctx2d.fillStyle = colors.unsung;
        ctx2d.fillText(String(n), x + w / 2, y + h * 1.25);
        ctx2d.restore();
    }

    /// Where a syllable part way along the line sits, ink only — its own text with a leading space
    /// trimmed off, in canvas pixels, laid out exactly as drawLine lays it. Null when there is no
    /// text to sit over.
    function syllableInkBox(box, line, layout, index) {
        const syllables = line.syllables || [];
        const ink = layout.ink;
        if (!ink || ink.index !== index) return null;

        // Summed from the line's left edge in the order drawLine adds them, so the dots land on
        // the same pixel the wipe starts from.
        let penX = offsetX + box.x * scale + layout.inset;
        for (let i = 0; i < index; i++) if (syllables[i].text) penX += layout.widths[i];

        return { left: penX + ink.lead, width: ink.width };
    }

    /// Three dots sitting just above a syllable part way along the line, counting down to it going
    /// out one per third — first in reading order, so left to right, mirrored right to left — the
    /// last going as the syllable lights. The host's painter draws the same count by the same rule.
    function drawLeadInDots(pageLayout, box, line, layout, index, target, t, baseline, fontSize) {
        const ink = syllableInkBox(box, line, layout, index);
        if (!ink) return;

        const r = Math.max(3, fontSize * 0.09);
        const gap = r * 3.4;
        const cx = ink.left + ink.width / 2;
        const y = baseline - fontSize * 1.12;
        const p = progress(t, line.leadIn.startSeconds, target.startSeconds);
        const goneOut = Math.min(3, Math.floor(p * 3));

        for (let physical = 0; physical < 3; physical++) {
            const order = lyrics.isRightToLeft ? 2 - physical : physical;
            const x = cx + (physical - 1) * gap;
            ctx2d.beginPath();
            ctx2d.arc(x, y, r, 0, Math.PI * 2);
            ctx2d.fillStyle = order >= goneOut ? pageLayout.sung : unsungFaint;
            ctx2d.fill();
            ctx2d.lineWidth = Math.max(1.5, r * 0.45);
            ctx2d.strokeStyle = outlineInk;
            ctx2d.stroke();
        }
    }

    /// At the line's start, a small block travels in to arrive as the first syllable lights, at the
    /// words' leading edge wherever the line's alignment puts them. Part
    /// way along, the run would cross words already sung in the same color, so a count of dots sits
    /// over the target syllable instead — see drawLeadInDots. The host's painter draws either by the
    /// same rule.
    function drawLeadIn(pageLayout, line, layout, t, baseline, fontSize) {
        const leadIn = line.leadIn;
        const box = line.position;
        const index = (leadIn && leadIn.arriveAtSyllable) || 0;
        const target = (line.syllables || [])[index];
        if (!leadIn || !box || !target || index < 0 || t < leadIn.startSeconds || t >= target.startSeconds) return;

        if (index > 0) {
            drawLeadInDots(pageLayout, box, line, layout, index, target, t, baseline, fontSize);
            return;
        }

        // Into the words' leading edge wherever they sit in the box: the run the timing gave, carried along.
        const rtl = lyrics.isRightToLeft;
        const run = box.x - leadIn.x;
        const to = box.x + (layout.inset + (rtl ? layout.width : 0)) / scale;
        let from = rtl ? to + run : to - run;

        // Off the start, the words sit further in than the edge the run was measured from, and a run
        // carried in from there could set off outside the picture: held inside the bounds.
        if (line.alignment === ALIGN_CENTER || line.alignment === ALIGN_END) {
            const bounds = lyrics.bounds || {};
            const frameLeft = bounds.x || 0;
            const frameRight = frameLeft + (bounds.width || DEFAULT_FRAME.width);
            from = rtl ? Math.min(from, frameRight) : Math.max(from, frameLeft);
        }

        const head = from + (to - from) * progress(t, leadIn.startSeconds, target.startSeconds);

        const w = 10 * scale;
        const h = box.height * 0.3 * scale;
        const x = offsetX + head * scale - w / 2;
        const y = baseline - fontSize * 0.35 - h / 2;

        ctx2d.fillStyle = pageLayout.sung;
        ctx2d.fillRect(x, y, w, h);
        ctx2d.lineWidth = 3 * scale;
        ctx2d.strokeStyle = outlineInk;
        ctx2d.strokeRect(x, y, w, h);
    }

    /// Where each line of a page sits: its own position, or stacked directly under the line before
    /// it, the first at the default spot. The host paints burned-in words by the same rule.
    function lineBoxes(lines) {
        const boxes = [];
        for (const line of lines) {
            const above = boxes[boxes.length - 1];
            boxes.push(line.position || { x: 40, y: above ? above.y + above.height : 40, width: 520, height: 48 });
        }
        return boxes;
    }

    function drawLine(pageLayout, line, box, layout, t) {
        const h = box.height * scale;
        const baseline = offsetY + box.y * scale + h * 0.8;
        let penX = offsetX + box.x * scale + layout.inset;
        const fontSize = layout.fontSize;

        ctx2d.textBaseline = 'alphabetic';
        ctx2d.font = layout.font;

        // Under the words: a line-start block overlaps the first letter, and the words must win.
        drawLeadIn(pageLayout, line, layout, t, baseline, fontSize);

        const syllables = line.syllables || [];
        for (let i = 0; i < syllables.length; i++) {
            const syl = syllables[i];
            if (!syl.text) continue;

            // Spacing is the provider's: a syllable is part of a word as often as it is a whole
            // one, so a space put in here would land inside every word that was split.
            const w = layout.widths[i];

            // The outline is what keeps the words legible over whatever is behind them.
            ctx2d.lineWidth = Math.max(2, fontSize * 0.09);
            ctx2d.lineJoin = 'round';
            ctx2d.strokeStyle = outlineInk;
            ctx2d.strokeText(syl.text, penX, baseline);

            ctx2d.fillStyle = pageLayout.unsung;
            ctx2d.fillText(syl.text, penX, baseline);

            // Linear, no easing.
            const span = syl.endSeconds - syl.startSeconds;
            const frac = span <= 0
                ? (t >= syl.startSeconds ? 1 : 0)
                : Math.max(0, Math.min(1, (t - syl.startSeconds) / span));

            if (frac > 0) {
                ctx2d.save();
                ctx2d.beginPath();
                // Clipped reveal over text already drawn, rather than a per-glyph color swap:
                // the wipe has to be able to stop part way through a letter.
                ctx2d.rect(lyrics.isRightToLeft ? penX + w * (1 - frac) : penX, baseline - h,
                    w * frac, h * 2);
                ctx2d.clip();
                ctx2d.fillStyle = pageLayout.sung;
                ctx2d.fillText(syl.text, penX, baseline);
                ctx2d.restore();
            }

            penX += w;
        }
    }

    function draw() {
        // Stops rescheduling once the words are gone so an idle screen is not redrawn at refresh rate.
        if (!lyrics) { frame = null; return; }
        frame = requestAnimationFrame(draw);

        // Null means nothing is holding the song — between numbers, or before the stream opens.
        // Drawing at zero then would light the first page over whatever is on screen.
        const t = clock();
        if (t === null || t === undefined) {
            if (!blank) wipe();
            return;
        }

        blank = false;
        sizeCanvas();
        ctx2d.clearRect(0, 0, canvas.width, canvas.height);

        const pages = visiblePages(t);

        for (const countIn of lyrics.countIns || []) drawCountIn(countIn, t);

        for (const page of pages) {
            const layout = pageLayout(page);
            (page.lines || []).forEach((line, i) => drawLine(layout, line, layout.boxes[i], layout.lines[i], t));
        }
    }

    function wipe() {
        ctx2d.clearRect(0, 0, canvas.width, canvas.height);
        blank = true;
    }

    /// Matches the backing store to the space the canvas actually occupies.
    /// <remarks>Measured, never assumed, and re-checked every frame: a hidden canvas measures zero,
    /// so sizing one before it is shown leaves a 1x1 buffer that draws a whole song into a single
    /// pixel.</remarks>
    function sizeCanvas() {
        // Drawn at the device's own pixels: a canvas scaled up afterwards shows the words soft.
        const dpr = window.devicePixelRatio || 1;
        const width = Math.max(1, Math.round(canvas.clientWidth * dpr));
        const height = Math.max(1, Math.round(canvas.clientHeight * dpr));

        if (canvas.width !== width || canvas.height !== height) {
            canvas.width = width;
            canvas.height = height;
        }

        // Fit the whole logical page, not just its height: a screen is whatever shape the room
        // bought, and scaling by height on a narrow one runs the words off the side.
        const bounds = (lyrics && lyrics.bounds) || null;
        const logicalW = (bounds && bounds.width) || DEFAULT_FRAME.width;
        const logicalH = (bounds && bounds.height) || DEFAULT_FRAME.height;
        scale = Math.min(canvas.width / logicalW, canvas.height / logicalH);

        // Centered in whatever is left over, so the words sit in the middle of the picture.
        offsetX = (canvas.width - logicalW * scale) / 2;
        offsetY = (canvas.height - logicalH * scale) / 2;
    }

    window.addEventListener('resize', () => { if (lyrics) sizeCanvas(); });

    return {
        /// Wipes what is drawn and keeps the timing: the next frame draws again if a song is held.
        clear() { wipe(); },

        /// The venue's `sung`, `unsung` and `outline` colors, each '#rrggbb' or null for the page's own.
        setColors({ sung, unsung, outline } = {}) {
            const hex = (value, own) => (typeof value === 'string' && /^#[0-9a-f]{6}$/i.test(value) ? value : own);
            colors = { sung: hex(sung, OWN_COLORS.sung), unsung: hex(unsung, OWN_COLORS.unsung), outline: hex(outline, OWN_COLORS.outline) };
            outlineInk = rgba(colors.outline, 0.85);
            unsungFaint = rgba(colors.unsung, 0.12);
            colorsVersion++;
        },

        /// `value` is the host's TimedLyrics, or null for a song with no words to draw.
        setLyrics(value) {
            lyrics = value && value.pages && value.pages.length > 0 ? value : null;

            // Cleared here rather than left to the loop: with no lyrics the loop returns before it
            // clears, so the last song's final page would stay lit over the next one.
            wipe();
            canvas.hidden = lyrics === null;

            if (!lyrics && frame) { cancelAnimationFrame(frame); frame = null; }
            if (lyrics && !frame) frame = requestAnimationFrame(draw);
        },
    };
}
