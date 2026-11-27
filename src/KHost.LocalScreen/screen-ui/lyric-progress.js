// Shows where the song's words are, beside the words themselves, as the venue's Lyric progress
// setting asks: the outro once the last word is sung, or who sings where across the whole song.
//
// Everything it draws comes from the host with the words (the bars are the console's own lanes,
// worked out there), so a song's progress can never sit over another song's words. It reads the
// same clock the words do, so seeks, rebuilt streams, tempo and the lead-in hold all land where
// the words land.

/// How long after the last word the outro box comes up: a held final note is still the song.
const OUTRO_SETTLE_SECONDS = 0.4;

/// Bar height per size, as a share of the screen's height, so a bar holds its proportion from a
/// laptop lid to a projector. index.html's --kh-progress-bar-h restates these (as vh) to keep the
/// words clear of the bar; a test holds the two together.
const PROGRESS_BAR_HEIGHTS = { small: 0.026, medium: 0.042, large: 0.066 };

/// The outro box's scale per size.
const PROGRESS_BOX_SCALES = { small: 0.8, medium: 1, large: 1.35 };

/// Gap from the screen's edge, as a share of the screen's height.
const PROGRESS_EDGE_GAP = 0.028;

/// Gap from the marquee when the bar shares its edge: the band already holds the bar off the edge.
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
    if (t < progress.lastWordSeconds + OUTRO_SETTLE_SECONDS) return 'none';
    // The last page can stay up past its last word; the box waits for it rather than covering it.
    if (typeof progress.wordsUntilSeconds === 'number' && t <= progress.wordsUntilSeconds) return 'none';
    if (progress.durationSeconds > 0 && t >= progress.durationSeconds) return 'none';

    return 'outro';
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
/// `marqueeInset(edge)` answers how far in from that edge the marquee reaches, in pixels, 0 when
/// it is not there.
function createLyricProgress(layer, clock, {
    doc = document,
    marqueeInset = () => 0,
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
    layer.appendChild(box);

    let progress = null;
    let sungColour = PROGRESS_OWN_COLOUR;
    let frame = 0;
    let lastDrawn = -Infinity;

    function edgeOf() { return progress && progress.position === 'top' ? 'top' : 'bottom'; }

    function place(el, offset) {
        if (edgeOf() === 'top') {
            el.style.top = `${offset}px`;
            el.style.bottom = '';
        } else {
            el.style.bottom = `${offset}px`;
            el.style.top = '';
        }
    }

    function roundedRect(ctx, x, y, w, h, r) {
        const radius = Math.max(0, Math.min(r, h / 2, w / 2));
        ctx.beginPath();
        ctx.moveTo(x + radius, y);
        ctx.arcTo(x + w, y, x + w, y + h, radius);
        ctx.arcTo(x + w, y + h, x, y + h, radius);
        ctx.arcTo(x, y + h, x, y, radius);
        ctx.arcTo(x, y, x + w, y, radius);
        ctx.closePath();
    }

    function drawBars(t) {
        const height = layer.clientHeight || 0;
        const width = layer.clientWidth || 0;
        const trackH = Math.max(4, height * (PROGRESS_BAR_HEIGHTS[progress.size] || PROGRESS_BAR_HEIGHTS.medium));
        const inset = width * PROGRESS_SIDE_INSET;
        const trackW = Math.max(0, width - inset * 2);
        const ratio = pixelRatio();

        canvas.style.left = `${inset}px`;
        canvas.style.width = `${trackW}px`;
        canvas.style.height = `${trackH}px`;
        const band = marqueeInset(edgeOf());
        place(canvas, height * (band > 0 ? PROGRESS_MARQUEE_GAP : PROGRESS_EDGE_GAP) + band);

        const pixelW = Math.round(trackW * ratio);
        const pixelH = Math.round(trackH * ratio);
        if (canvas.width !== pixelW) canvas.width = pixelW;
        if (canvas.height !== pixelH) canvas.height = pixelH;

        const ctx = canvas.getContext('2d');
        if (!ctx) return;
        ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
        ctx.clearRect(0, 0, trackW, trackH);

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

        // What has been sung, washed over as the console washes it.
        const head = xOf(Math.max(0, t));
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
        const height = layer.clientHeight || 0;
        box.style.setProperty('--kh-progress-scale', String(PROGRESS_BOX_SCALES[progress.size] || 1));
        place(box, height * 0.04 + marqueeInset(edgeOf()));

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
        box.dataset.on = phase === 'outro' ? 'true' : 'false';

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

            // Read by the page's stylesheet, which shrinks the words away from a bar's edge.
            if (lyricProgressHasBars(progress)) {
                layer.dataset.bars = progress.position === 'top' ? 'top' : 'bottom';
                layer.dataset.size = PROGRESS_BAR_HEIGHTS[progress.size] ? progress.size : 'medium';
            } else {
                delete layer.dataset.bars;
                delete layer.dataset.size;
            }

            lastDrawn = -Infinity;
            tick();
            if (progress && !frame) frame = requestFrame(loop);
        },

        /// The venue's sung-words colour, for lanes the song gave none; null puts the screen's own back.
        setColours({ sung } = {}) {
            sungColour = sung || PROGRESS_OWN_COLOUR;
        },
    };
}
