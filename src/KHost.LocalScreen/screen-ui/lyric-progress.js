// Shows where the song's words are, beside the words themselves, as the venue's Lyric progress
// setting asks: the outro once the last word is sung, or who sings where across the whole song.
//
// Everything it draws comes from the host with the words (the bars are the console's own lanes,
// worked out there), so a song's progress can never sit over another song's words. It reads the
// same clock the words do, so seeks, rebuilt streams, tempo and the lead-in hold all land where
// the words land.
//
// It is the 'lyric-progress' component: a band the screen layout (screen-layout.js) puts in a row
// and stacks with the marquee. The bars draw in the element the layout places, which the stylesheet
// sizes from the data attributes set here; the outro box sits at that row's edge of the words' area.

/// How long after the last word the outro box comes up: a held final note is still the song.
const OUTRO_SETTLE_SECONDS = 0.4;

/// Bar height per size, as a share of the screen's height, so a bar holds its proportion from a
/// laptop lid to a projector. index.html's --kh-progress-bar-h restates these (as vh) to give the
/// bar its room in the band; a test holds the two together.
const PROGRESS_BAR_HEIGHTS = { small: 0.026, medium: 0.042, large: 0.066, 'extra-large': 0.084 };

/// The outro box's scale per size.
const PROGRESS_BOX_SCALES = { small: 0.8, medium: 1, large: 1.35, 'extra-large': 1.7 };

/// The outro box's gap from its edge of the words' area, as a share of the screen's height.
const PROGRESS_BOX_GAP = 0.04;

/// Gap from the screen's edge, as a share of the screen's height. index.html restates it.
const PROGRESS_EDGE_GAP = 0.028;

/// Gap from the marquee when the bar shares its edge: the band already holds the bar off the edge.
/// index.html restates it.
const PROGRESS_MARQUEE_GAP = 0.014;

/// Inset from the screen's sides, as a share of its width.
const PROGRESS_SIDE_INSET = 0.03;

/// The screen's own sung-words colour, for a lane the song gave none and a venue with no theme.
const PROGRESS_OWN_COLOUR = '#8558fa';

/// At most this often: the bars move by a pixel a second, so a full frame rate buys nothing.
const PROGRESS_FRAME_MS = 33;

/// What the progress shows at song position t: 'none', 'bars', or 'outro' (the box).
function lyricProgressPhase(t, progress) {
    if (!progress || t === null || t === undefined) return 'none';

    if (progress.mode === 'bars') return lyricProgressHasBars(progress) ? 'bars' : 'none';

    if (progress.mode !== 'outro') return 'none';
    const from = lyricProgressOutroFrom(progress);
    if (from === null || t <= from) return 'none';
    if (progress.durationSeconds > 0 && t >= progress.durationSeconds) return 'none';

    return 'outro';
}

/// When the outro begins: once the last word has settled (a held final note is still the song) and
/// the last page has left, since a page can stay up past its last word. Either alone will do; null
/// with neither. The screen layout's Outro moment starts here too, so the box and the moment agree.
function lyricProgressOutroFrom({ lastWordSeconds, wordsUntilSeconds } = {}) {
    let from = null;
    if (typeof lastWordSeconds === 'number') from = lastWordSeconds + OUTRO_SETTLE_SECONDS;
    if (typeof wordsUntilSeconds === 'number') from = from === null ? wordsUntilSeconds : Math.max(from, wordsUntilSeconds);
    return from;
}

/// Whether these bars will draw at all: the words make room only for bars that will.
function lyricProgressHasBars(progress) {
    return !!progress && progress.mode === 'bars' && Array.isArray(progress.lanes) && progress.lanes.length > 0 && progress.durationSeconds > 0;
}

/// When the last page of these words leaves the screen, or null with no pages.
function lyricProgressWordsUntil(lyrics) {
    const pages = (lyrics && lyrics.pages) || [];
    let until = null;
    for (const page of pages) {
        if (typeof page.showUntilSeconds === 'number' && (until === null || page.showUntilSeconds > until)) until = page.showUntilSeconds;
    }
    return until;
}

/// Whole seconds left in the song, or null with no length to count down to.
function lyricProgressSecondsLeft(t, progress) {
    if (!progress || !(progress.durationSeconds > 0)) return null;
    return Math.max(0, Math.ceil(progress.durationSeconds - Math.max(0, t)));
}

/// How much of the outro is still to come, 1 at the last word and 0 at the end; null with no length.
function lyricProgressOutroLeft(t, progress) {
    if (!progress || !(progress.durationSeconds > 0)) return null;
    const outro = progress.durationSeconds - progress.lastWordSeconds;
    if (outro <= 0) return 0;
    return Math.max(0, Math.min(1, (progress.durationSeconds - t) / outro));
}

/// Lane i of count as a fraction of the track's height, as the console's lanes are banded: a lone
/// lane is half the track; stacked lanes take more of their band so each stays thick enough to see.
function lyricProgressLaneBand(index, count) {
    const band = 1 / count;
    const height = band * (count === 1 ? 0.5 : 0.7);
    return { y: band * index + (band - height) / 2, height };
}

function formatProgressClock(seconds) {
    return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

/// `clock` answers the song position in seconds, or null when nothing is holding the song.
/// `layer` is the bars' element in their row; `boxLayer` the words' area, where the outro box goes
/// (the layer itself, where there is no separate one). `screenHeight` is what the bars' and gaps'
/// shares are of, as the stylesheet's vh are.
function createLyricProgress(layer, clock, {
    doc = document,
    boxLayer = layer,
    screenHeight = () => (doc.documentElement && doc.documentElement.clientHeight) || layer.clientHeight || 0,
    requestFrame = (f) => requestAnimationFrame(f),
    now = () => performance.now(),
    pixelRatio = () => (typeof window !== 'undefined' && window.devicePixelRatio) || 1,
} = {}) {
    const canvas = doc.createElement('canvas');
    canvas.className = 'kh-progress__bars';
    canvas.hidden = true;

    const box = doc.createElement('div');
    box.className = 'kh-progress__outro';
    const row = doc.createElement('div');
    row.className = 'kh-progress__outro-row';
    const label = doc.createElement('span');
    label.className = 'kh-progress__outro-label';
    label.textContent = '\u266a Outro';
    const left = doc.createElement('span');
    left.className = 'kh-progress__outro-left';
    row.appendChild(label);
    row.appendChild(left);
    const meter = doc.createElement('div');
    meter.className = 'kh-progress__outro-meter';
    const fill = doc.createElement('i');
    meter.appendChild(fill);
    box.appendChild(row);
    box.appendChild(meter);

    layer.appendChild(canvas);
    boxLayer.appendChild(box);

    let progress = null;
    let sungColour = PROGRESS_OWN_COLOUR;
    let frame = 0;
    let lastDrawn = -Infinity;

    // The screen layout's say: the row's edge and the size step; whether the marquee sits between
    // the bar and the screen's edge (the bar then sits closer in, against the marquee) or between
    // the bar and the words (the words' wider gap is the marquee's to keep then); and whether the
    // layout shows it at all at this moment, which the outro box in the words' area follows.
    let placement = { edge: 'bottom', size: 'medium', besideMarquee: false, marqueeInside: false, shown: true };

    function edgeOf() {
        return placement.edge === 'top' ? 'top' : 'bottom';
    }

    function sizeOf() {
        return PROGRESS_BAR_HEIGHTS[placement.size] ? placement.size : 'medium';
    }

    /// Read by the page's stylesheet, which gives the bars their room in the row; bars that will not
    /// draw take none. The size step itself is the layout's data-size on the same element.
    function mark() {
        if (lyricProgressHasBars(progress)) layer.dataset.bars = edgeOf();
        else delete layer.dataset.bars;

        if (placement.besideMarquee) layer.dataset.besideMarquee = 'true';
        else delete layer.dataset.besideMarquee;

        if (placement.marqueeInside) layer.dataset.marqueeInside = 'true';
        else delete layer.dataset.marqueeInside;
    }

    function pinToEdge(el, offset) {
        if (edgeOf() === 'top') {
            setStyle(el, 'top', `${offset}px`);
            setStyle(el, 'bottom', '');
        } else {
            setStyle(el, 'bottom', `${offset}px`);
            setStyle(el, 'top', '');
        }
    }

    /// The words' rounded rectangle (lyrics-overlay.js), its corners kept within the box.
    function roundedRect(ctx, x, y, w, h, r) {
        canvasRoundedRect(ctx, x, y, w, h, Math.max(0, Math.min(r, h / 2, w / 2)));
    }

    // What stays put between ticks (the track, the outro's hatching and every lane), drawn once on an
    // off-page canvas and stamped each tick; drawn again only when the bars, their size or the
    // sung colour change. Only the wash and the playhead move.
    let still = null;
    let stillKey = null;
    let stillFor = null;

    /// The track, the hatched outro and the lanes, in the track's own pixels (the transform set).
    function drawStill(ctx, trackW, trackH) {
        const duration = progress.durationSeconds;
        const xOf = (seconds) => Math.max(0, Math.min(1, seconds / duration)) * trackW;

        // The track, as the console's scrim.
        roundedRect(ctx, 0, 0, trackW, trackH, trackH / 2);
        ctx.fillStyle = 'rgba(0, 0, 0, 0.55)';
        ctx.fill();

        ctx.save();
        roundedRect(ctx, 0, 0, trackW, trackH, trackH / 2);
        ctx.clip();

        // The outro, hatched from the last word to the end, named where there is room to.
        const outroAt = xOf(progress.lastWordSeconds);
        if (outroAt < trackW) {
            ctx.save();
            ctx.beginPath();
            ctx.rect(outroAt, 0, trackW - outroAt, trackH);
            ctx.clip();
            ctx.strokeStyle = 'rgba(255, 255, 255, 0.13)';
            ctx.lineWidth = Math.max(1, trackH * 0.12);
            const step = Math.max(5, trackH * 0.55);
            for (let x = outroAt - trackH; x < trackW + trackH; x += step) {
                ctx.beginPath();
                ctx.moveTo(x, trackH);
                ctx.lineTo(x + trackH, 0);
                ctx.stroke();
            }

            const fontSize = trackH * 0.52;
            ctx.font = `700 ${fontSize}px system-ui, sans-serif`;
            if (trackH >= 12 && ctx.measureText('OUTRO').width + trackH < trackW - outroAt) {
                ctx.fillStyle = 'rgba(255, 255, 255, 0.7)';
                ctx.textAlign = 'center';
                ctx.textBaseline = 'middle';
                ctx.fillText('OUTRO', (outroAt + trackW) / 2, trackH / 2 + 0.5);
            }
            ctx.restore();
        }

        // Who sings where.
        const lanes = progress.lanes;
        lanes.forEach((lane, index) => {
            const band = lyricProgressLaneBand(index, lanes.length);
            const y = band.y * trackH;
            const h = band.height * trackH;
            ctx.fillStyle = lane.color || sungColour;
            for (const span of lane.spans || []) {
                const x = xOf(span.start);
                roundedRect(ctx, x, y, Math.max(2, xOf(span.end) - x), h, Math.min(3, h / 2));
                ctx.fill();
            }
        });
        ctx.restore();
    }

    /// The still part, ready to stamp at the bars' pixel size; null where no off-page canvas can be had.
    function stillLayer(pixelW, pixelH, ratio, trackW, trackH) {
        const key = `${trackW},${trackH},${ratio},${sungColour}`;
        if (still && stillKey === key && stillFor === progress) return still;

        still = still || doc.createElement('canvas');
        still.width = pixelW;
        still.height = pixelH;
        const ctx = still.getContext && still.getContext('2d');
        if (!ctx) { still = null; return null; }
        ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
        ctx.clearRect(0, 0, trackW, trackH);
        drawStill(ctx, trackW, trackH);
        stillKey = key;
        stillFor = progress;
        return still;
    }

    /// Writes a style only when it changes: the bars sit still while the song plays.
    function setStyle(el, name, value) {
        if (el.style[name] !== value) el.style[name] = value;
    }

    function drawBars(t) {
        const height = screenHeight();
        const width = layer.clientWidth || 0;
        const trackH = Math.max(4, height * PROGRESS_BAR_HEIGHTS[sizeOf()]);
        const inset = width * PROGRESS_SIDE_INSET;
        const trackW = Math.max(0, width - inset * 2);
        const ratio = pixelRatio();

        setStyle(canvas, 'left', `${inset}px`);
        setStyle(canvas, 'width', `${trackW}px`);
        setStyle(canvas, 'height', `${trackH}px`);
        // From the band's outer side: the screen's edge, or the marquee's inner edge beside it.
        pinToEdge(canvas, height * (placement.besideMarquee ? PROGRESS_MARQUEE_GAP : PROGRESS_EDGE_GAP));

        const pixelW = Math.round(trackW * ratio);
        const pixelH = Math.round(trackH * ratio);

        // A row not yet placed has no width. A song the page mixes itself has a clock before it
        // plays, so this runs then; drawing would throw (a canvas with no pixels can't be stamped)
        // and take the words' handler down with it. The next frame draws once the row has room.
        if (pixelW <= 0 || pixelH <= 0) return;

        if (canvas.width !== pixelW) canvas.width = pixelW;
        if (canvas.height !== pixelH) canvas.height = pixelH;

        const ctx = canvas.getContext('2d');
        if (!ctx) return;
        ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
        ctx.clearRect(0, 0, trackW, trackH);

        const layerBelow = stillLayer(pixelW, pixelH, ratio, trackW, trackH);
        if (layerBelow) {
            // Pixel for pixel, so the stamp is exactly what drawing it here would have been.
            ctx.setTransform(1, 0, 0, 1, 0, 0);
            ctx.drawImage(layerBelow, 0, 0);
            ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
        } else {
            drawStill(ctx, trackW, trackH);
        }

        const duration = progress.durationSeconds;
        const xOf = (seconds) => Math.max(0, Math.min(1, seconds / duration)) * trackW;

        // What has been sung, washed over as the console washes it.
        const head = xOf(Math.max(0, t));
        ctx.save();
        roundedRect(ctx, 0, 0, trackW, trackH, trackH / 2);
        ctx.clip();
        ctx.fillStyle = 'rgba(255, 255, 255, 0.22)';
        ctx.fillRect(0, 0, head, trackH);
        ctx.restore();

        // The playhead.
        const radius = Math.max(3, Math.min(trackH * 0.42, 14));
        ctx.beginPath();
        ctx.arc(Math.max(radius, Math.min(trackW - radius, head)), trackH / 2, radius, 0, Math.PI * 2);
        ctx.shadowColor = sungColour;
        ctx.shadowBlur = radius * 1.6;
        ctx.fillStyle = '#ffffff';
        ctx.fill();
        ctx.shadowBlur = 0;
    }

    function drawOutro(t) {
        box.style.setProperty('--kh-progress-scale', String(PROGRESS_BOX_SCALES[sizeOf()]));
        // From the words' edge on the bars' side, so it clears the band and any spot row there.
        pinToEdge(box, screenHeight() * PROGRESS_BOX_GAP);

        const secondsLeft = lyricProgressSecondsLeft(t, progress);
        left.textContent = secondsLeft === null ? '' : formatProgressClock(secondsLeft);
        left.hidden = secondsLeft === null;

        const share = lyricProgressOutroLeft(t, progress);
        meter.hidden = share === null;
        fill.style.width = `${(share ?? 0) * 100}%`;
    }

    function tick() {
        const t = progress ? clock() : null;
        const phase = lyricProgressPhase(t, progress);

        canvas.hidden = phase !== 'bars';
        box.dataset.on = phase === 'outro' && placement.shown ? 'true' : 'false';

        if (phase === 'bars') drawBars(t);
        else if (phase === 'outro') drawOutro(t);

        return phase;
    }

    function loop() {
        frame = 0;
        if (!progress) { tick(); return; }

        const at = now();
        if (at - lastDrawn >= PROGRESS_FRAME_MS) {
            lastDrawn = at;
            tick();
        }
        frame = requestFrame(loop);
    }

    return {
        /// What the progress shows right now: 'none', 'bars' or 'outro'.
        get phase() { return lyricProgressPhase(progress ? clock() : null, progress); },

        /// Moves the progress to the clock now rather than on the next frame.
        tick,

        /// The host's progress for the words just received; null clears it.
        set(next) {
            progress = next && (next.mode === 'bars' || next.mode === 'outro') ? next : null;
            mark();

            lastDrawn = -Infinity;
            tick();
            if (progress && !frame) frame = requestFrame(loop);
        },

        /// Where the screen layout puts it: `edge` ('top' or 'bottom', its row), `size` (its step),
        /// `besideMarquee` (the marquee is between it and the screen's edge), `marqueeInside` (the
        /// marquee is between it and the words) and `shown` (on screen at this moment).
        place({ edge = 'bottom', size = 'medium', besideMarquee = false, marqueeInside = false, shown = true } = {}) {
            const next = { edge, size, besideMarquee, marqueeInside, shown };
            if (Object.keys(next).every((k) => placement[k] === next[k])) return;

            placement = next;
            mark();
            lastDrawn = -Infinity;
            tick();
        },

        /// The venue's sung-words colour, for lanes the song gave none; null puts the screen's own back.
        setColours({ sung } = {}) {
            sungColour = sung || PROGRESS_OWN_COLOUR;
        },
    };
}

// The component: the layout places the element; its content is the progress the host sends with the
// words (the timed-lyrics message), never a screen-component message of its own.
registerComponent('lyric-progress', {
    band: true,
    moments: SCREEN_SONG_MOMENTS,

    create(doc, ctx = {}) {
        const layer = doc.createElement('div');
        layer.className = 'kh-progress';
        layer.khProgress = createLyricProgress(layer, ctx.clock || (() => null), {
            doc,
            boxLayer: ctx.wordsLayer || layer,
            ...(ctx.requestFrame ? { requestFrame: ctx.requestFrame } : {}),
        });
        return layer;
    },

    update(layer, content, ctx = {}) {
        // The venue's sung colour, for lanes the song gave none.
        layer.khProgress.setColours({ sung: ctx.theme && ctx.theme.lyricsSung });
        layer.khProgress.set(content || null);
        return !!content;
    },

    placed(layer, placement) {
        layer.khProgress.place({
            edge: placement.row === 'top' ? 'top' : 'bottom',
            size: placement.size,
            besideMarquee: placement.outer === 'marquee',
            marqueeInside: placement.inner === 'marquee',
            shown: placement.state === 'on',
        });
    },
});
