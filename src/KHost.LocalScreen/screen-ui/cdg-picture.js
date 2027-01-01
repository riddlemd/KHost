// A CD+G song's own picture, drawn here from the disc's bytes on the song's clock, with the disc's
// background keyed out so whatever is behind the song (the venue's background) shows through its words.
//
// The host sends the bytes' address with the load when a venue shows its own background behind a CD+G
// (the stream is then the song's audio alone). Nothing here knows the page: the caller hands in the
// canvas and the clock, so a second page (the host's own preview of the screen) can mount it too.
//
// How a disc is keyed:
//  - The background is the palette INDEX the disc last filled the screen with (Memory Preset), followed
//    each time it is sent: a disc may change it mid-song. Never an RGB value, so words drawn in another
//    index that happens to share the fill's color stay.
//  - The border's index (Border Preset) is keyed with it, inside the border only.
//  - A box drawn behind the words in another index is not the fill, so it stays.
//  - A title card or picture (most of the screen not the fill) shows whole, background and all: from the
//    moment it starts drawing when it gets that far within the page, until the fill comes back.
//
// The decoder follows ffmpeg's cdgraphics, which draws the same disc for every other display, so a pixel
// here is the pixel the encoded stream shows: screen-ui-tests holds it to ffmpeg's own decode.

/// The disc's picture in pixels, and the border round its inner area.
const CDG_WIDTH = 300;
const CDG_HEIGHT = 216;
const CDG_BORDER_WIDTH = 6;
const CDG_BORDER_HEIGHT = 12;
const CDG_INNER_PIXELS = (CDG_WIDTH - 2 * CDG_BORDER_WIDTH) * (CDG_HEIGHT - 2 * CDG_BORDER_HEIGHT);

/// Subcode packets: 24 bytes each, 300 a second.
const CDG_PACKET_BYTES = 24;
const CDG_PACKETS_PER_SECOND = 300;

/// How often the picture can change on screen: the stream's own rate for a CD+G (HlsArguments).
const CDG_FRAMES_PER_SECOND = 30;

/// The title-card rule: the disc's own picture shows whole while less than ENTER of the inner area is
/// the fill anywhere within the next LOOKAHEAD seconds of the same page (Memory Preset to Memory
/// Preset), and stays while less than LEAVE is, with a short fade between the two looks. Looking ahead
/// shows a card whole from its first tile, rather than floating in pieces while it is drawn.
const CDG_CARD_ENTER = 0.5;
const CDG_CARD_LEAVE = 0.6;
const CDG_CARD_LOOKAHEAD_SECONDS = 5;
const CDG_CARD_FADE_SECONDS = 0.27;

/// The instructions a disc draws with (the low six bits of a packet's second byte).
const CDG_MEMORY_PRESET = 1;
const CDG_BORDER_PRESET = 2;
const CDG_TILE_BLOCK = 6;
const CDG_SCROLL_PRESET = 20;
const CDG_SCROLL_COPY = 24;
const CDG_TRANSPARENT_COLOR = 28;
const CDG_LOAD_PALETTE_LOW = 30;
const CDG_LOAD_PALETTE_HIGH = 31;
const CDG_TILE_BLOCK_XOR = 38;

/// A fresh disc: every pixel index 0, a black palette, the fill and border index 0.
function createCdgState() {
    const inner = new Int32Array(16);
    inner[0] = CDG_INNER_PIXELS;
    return {
        index: new Uint8Array(CDG_WIDTH * CDG_HEIGHT),
        // r, g, b, a per palette entry, as the picture shows it (alpha from Define Transparent Color).
        palette: new Uint8Array(64).fill(0).map((_, i) => (i % 4 === 3 ? 255 : 0)),
        // The transparency each entry takes at the next palette load (ffmpeg's alpha table).
        alpha: new Uint8Array(16).fill(255),
        // How many inner-area pixels hold each index: the fill's share is the title-card rule's measure.
        inner,
        fill: 0,
        border: 0,
        hscroll: 0,
        vscroll: 0,
        pages: 0,
        packets: 0,
    };
}

function cdgInInner(x, y) {
    return x >= CDG_BORDER_WIDTH && x < CDG_WIDTH - CDG_BORDER_WIDTH && y >= CDG_BORDER_HEIGHT && y < CDG_HEIGHT - CDG_BORDER_HEIGHT;
}

/// Sets one pixel, keeping the inner-area count.
function cdgPut(state, x, y, color) {
    const i = y * CDG_WIDTH + x;
    const old = state.index[i];
    if (old === color) return;
    state.index[i] = color;
    if (cdgInInner(x, y)) {
        state.inner[old]--;
        state.inner[color]++;
    }
}

function cdgRecount(state) {
    state.inner.fill(0);
    for (let y = CDG_BORDER_HEIGHT; y < CDG_HEIGHT - CDG_BORDER_HEIGHT; y++) {
        for (let x = CDG_BORDER_WIDTH; x < CDG_WIDTH - CDG_BORDER_WIDTH; x++) state.inner[state.index[y * CDG_WIDTH + x]]++;
    }
}

/// ffmpeg's scroll: the picture moves by whole tiles (and its fine offset), and what it uncovers is
/// filled with a color (preset) or with what went off the other edge (copy).
function cdgScroll(state, bytes, d, rollOver) {
    const color = bytes[d] & 0x0f;
    const hcmd = (bytes[d + 1] & 0x30) >> 4;
    const vcmd = (bytes[d + 2] & 0x30) >> 4;
    const hOffset = Math.min(bytes[d + 1] & 0x07, CDG_BORDER_WIDTH - 1);
    const vOffset = Math.min(bytes[d + 2] & 0x0f, CDG_BORDER_HEIGHT - 1);

    let hinc = hOffset - state.hscroll;
    let vinc = state.vscroll - vOffset;
    state.hscroll = hOffset;
    state.vscroll = vOffset;

    if (vcmd === 2) vinc -= 12; // up
    if (vcmd === 1) vinc += 12; // down
    if (hcmd === 2) hinc -= 6; // left
    if (hcmd === 1) hinc += 6; // right

    if (!hinc && !vinc) return false;

    const W = CDG_WIDTH, H = CDG_HEIGHT;
    const from = state.index;
    const to = new Uint8Array(W * H);

    const length = W - Math.abs(hinc);
    for (let y = Math.max(0, vinc); y < Math.min(H + vinc, H); y++) {
        const target = y * W + Math.max(0, hinc);
        const source = (y - vinc) * W + Math.max(0, hinc) - hinc;
        to.set(from.subarray(source, source + length), target);
    }

    // Rows, then columns, uncovered: each from the same place in the old picture as ffmpeg takes them.
    const fillRect = (outX, outY, inX, inY, w, h) => {
        for (let y = 0; y < h; y++) {
            for (let x = 0; x < w; x++) {
                to[(outY + y) * W + outX + x] = rollOver ? from[(inY + y) * W + inX + x] : color;
            }
        }
    };

    if (vinc > 0) fillRect(0, 0, 0, H - vinc, W, vinc);
    else if (vinc < 0) fillRect(0, H + vinc, 0, 0, W, -vinc);

    if (hinc > 0) fillRect(0, 0, W - hinc, 0, hinc, H);
    else if (hinc < 0) fillRect(W + hinc, 0, 0, 0, -hinc, H);

    state.index = to;
    cdgRecount(state);
    return true;
}

/// Applies the packet at `offset`; true when the picture, the palette or what is keyed changed.
function applyCdgPacket(state, bytes, offset) {
    state.packets++;
    if ((bytes[offset] & 0x3f) !== 0x09) return false;

    const instruction = bytes[offset + 1] & 0x3f;
    const d = offset + 4;

    switch (instruction) {
        case CDG_MEMORY_PRESET: {
            // The background from now on, sent on every repeat; the screen is filled on the first only.
            const color = bytes[d] & 0x0f;
            const moved = state.fill !== color;
            state.fill = color;
            if ((bytes[d + 1] & 0x0f) !== 0) return moved;

            state.index.fill(color);
            state.inner.fill(0);
            state.inner[color] = CDG_INNER_PIXELS;
            state.pages++;
            return true;
        }

        case CDG_BORDER_PRESET: {
            const color = bytes[d] & 0x0f;
            state.border = color;
            // As ffmpeg draws it: only when the second byte's low bits are clear.
            if ((bytes[d + 1] & 0x0f) !== 0) return true;
            for (let y = 0; y < CDG_HEIGHT; y++) {
                for (let x = 0; x < CDG_WIDTH; x++) {
                    if (!cdgInInner(x, y)) state.index[y * CDG_WIDTH + x] = color;
                }
            }
            return true;
        }

        case CDG_TILE_BLOCK:
        case CDG_TILE_BLOCK_XOR: {
            const c0 = bytes[d] & 0x0f;
            const c1 = bytes[d + 1] & 0x0f;
            const row = (bytes[d + 2] & 0x1f) * 12 + state.vscroll;
            const column = (bytes[d + 3] & 0x3f) * 6 + state.hscroll;
            if (row > CDG_HEIGHT - 12 || column > CDG_WIDTH - 6) return false;

            const xor = instruction === CDG_TILE_BLOCK_XOR;
            for (let y = 0; y < 12; y++) {
                const bits = bytes[d + 4 + y];
                for (let x = 0; x < 6; x++) {
                    let color = (bits >> (5 - x)) & 1 ? c1 : c0;
                    if (xor) color = (color ^ state.index[(row + y) * CDG_WIDTH + column + x]) & 0x0f;
                    cdgPut(state, column + x, row + y, color);
                }
            }
            return true;
        }

        case CDG_SCROLL_PRESET:
        case CDG_SCROLL_COPY:
            return cdgScroll(state, bytes, d, instruction === CDG_SCROLL_COPY);

        case CDG_TRANSPARENT_COLOR:
            // Taken at the next palette load, as ffmpeg takes it.
            for (let i = 0; i < 16; i++) state.alpha[i] = 255 - ((bytes[d + i] & 0x3f) << 2);
            return false;

        case CDG_LOAD_PALETTE_LOW:
        case CDG_LOAD_PALETTE_HIGH: {
            const base = instruction === CDG_LOAD_PALETTE_LOW ? 0 : 8;
            for (let i = 0; i < 8; i++) {
                const color = ((bytes[d + 2 * i] << 6) + (bytes[d + 2 * i + 1] & 0x3f)) & 0xffff;
                const entry = (base + i) * 4;
                state.palette[entry] = ((color >> 8) & 0x0f) * 17;
                state.palette[entry + 1] = ((color >> 4) & 0x0f) * 17;
                state.palette[entry + 2] = (color & 0x0f) * 17;
                state.palette[entry + 3] = state.alpha[base + i];
            }
            return true;
        }

        default:
            return false;
    }
}

/// Decodes a disc against song time, keyed by the rules above.
/// `keyed: false` draws the disc whole, as the encoded stream shows it.
function createCdgDecoder(bytes, { keyed = true } = {}) {
    const fps = CDG_FRAMES_PER_SECOND;
    const packets = Math.floor(bytes.length / CDG_PACKET_BYTES);
    const frames = Math.max(1, Math.ceil(packets * fps / CDG_PACKETS_PER_SECOND));

    /// Packets drawn by the end of frame f.
    const packetsBy = (f) => Math.min(packets, Math.floor((f + 1) * CDG_PACKETS_PER_SECOND / fps));

    // One pass at load: the fill's share of the inner area and the page, frame by frame.
    const coverage = new Float32Array(frames);
    const page = new Int32Array(frames);
    {
        const pass = createCdgState();
        for (let f = 0, p = 0; f < frames; f++) {
            for (const upTo = packetsBy(f); p < upTo; p++) applyCdgPacket(pass, bytes, p * CDG_PACKET_BYTES);
            coverage[f] = pass.inner[pass.fill] / CDG_INNER_PIXELS;
            page[f] = pass.pages;
        }
    }

    // Looking back from the end: a frame shows the disc whole when its page gets under ENTER within
    // the look-ahead; then it stays whole while under LEAVE.
    const whole = new Uint8Array(frames);
    const lookahead = Math.round(CDG_CARD_LOOKAHEAD_SECONDS * fps);
    for (let f = frames - 1, next = -1; f >= 0; f--) {
        if (f + 1 < frames && page[f + 1] !== page[f]) next = -1;
        if (coverage[f] < CDG_CARD_ENTER) next = f;
        whole[f] = next >= 0 && next - f <= lookahead ? 1 : 0;
    }
    for (let f = 1; f < frames; f++) {
        if (!whole[f] && whole[f - 1] && page[f] === page[f - 1] && coverage[f] < CDG_CARD_LEAVE) whole[f] = 1;
    }

    const disc = new Float32Array(frames);
    const step = 1 / Math.max(1, fps * CDG_CARD_FADE_SECONDS);
    for (let f = 0, m = whole[0]; f < frames; f++) {
        m = whole[f] ? Math.min(1, m + step) : Math.max(0, m - step);
        disc[f] = keyed ? m : 1;
    }

    let state = createCdgState();
    let drawn = -1;
    const out = new Uint8ClampedArray(CDG_WIDTH * CDG_HEIGHT * 4);

    /// The frame song time `t` falls in; -1 before the song starts (a lead-in's hold).
    function frameIndex(t) {
        if (!(t >= 0)) return -1;
        return Math.min(frames - 1, Math.floor(t * fps));
    }

    function draw(f) {
        const clearAlpha = Math.round(255 * disc[f]);
        const { index, palette, fill, border } = state;

        for (let y = 0, i = 0; y < CDG_HEIGHT; y++) {
            const borderRow = y < CDG_BORDER_HEIGHT || y >= CDG_HEIGHT - CDG_BORDER_HEIGHT;
            for (let x = 0; x < CDG_WIDTH; x++, i++) {
                const c = index[i];
                const inBorder = borderRow || x < CDG_BORDER_WIDTH || x >= CDG_WIDTH - CDG_BORDER_WIDTH;
                const clear = c === fill || (inBorder && c === border);
                const entry = c * 4;
                // A color the disc made see-through (Define Transparent Color) goes over black, as the
                // encoded stream lays the disc on a black canvas.
                const a = palette[entry + 3];
                const o = i * 4;
                out[o] = (palette[entry] * a) / 255;
                out[o + 1] = (palette[entry + 1] * a) / 255;
                out[o + 2] = (palette[entry + 2] * a) / 255;
                out[o + 3] = clear ? clearAlpha : 255;
            }
        }
        return out;
    }

    return {
        frames,
        framesPerSecond: fps,
        frameIndex,

        /// How far the disc's own picture shows whole at frame f: 1 is the title-card look, 0 keyed.
        discPicture(f) { return disc[Math.max(0, Math.min(frames - 1, f))]; },

        /// The fill's share of the inner area at frame f.
        coverage(f) { return coverage[Math.max(0, Math.min(frames - 1, f))]; },

        /// RGBA (straight alpha) for song time t, or null before the song starts. The same buffer each
        /// call; a frame already drawn is handed back as it is. The clock going back (a seek, a reload)
        /// replays the disc from its start, which takes a few milliseconds.
        frameAt(t) {
            const f = frameIndex(t);
            if (f < 0) return null;
            if (f === drawn) return out;

            if (f < drawn) state = createCdgState();
            for (const upTo = packetsBy(f); state.packets < upTo;) applyCdgPacket(state, bytes, state.packets * CDG_PACKET_BYTES);

            drawn = f;
            return draw(f);
        },

        /// The raw picture after the first `count` packets, from a fresh disc: its indexes, palette,
        /// fill and border. For checking against ffmpeg's own decode.
        snapshot(count) {
            const s = createCdgState();
            for (let p = 0; p < Math.min(count, packets); p++) applyCdgPacket(s, bytes, p * CDG_PACKET_BYTES);
            return { index: s.index, palette: s.palette, fill: s.fill, border: s.border };
        },
    };
}

/// Draws a disc into `canvas` on the song's clock, above what is behind the song and under the words.
///
/// options:
///  - clock: () => song seconds, or null while nothing holds the song (a stream being handed over):
///    the last frame is held then rather than guessed.
///  - fetchBytes: (url) => Promise of an ArrayBuffer (defaults to fetch).
///  - requestFrame: (callback) => id (defaults to requestAnimationFrame).
///  - createBuffer: () => a 300x216 canvas the frame is put into before it is scaled.
///  - pixelRatio: () => device pixels per CSS pixel.
///  - reportError: (message) => void.
function createCdgPicture(canvas, options) {
    const clock = options.clock;
    const fetchBytes = options.fetchBytes || ((url) => fetch(url).then((r) => {
        if (!r.ok) throw new Error(`HTTP ${r.status}`);
        return r.arrayBuffer();
    }));
    const requestFrame = options.requestFrame || ((callback) => requestAnimationFrame(callback));
    const reportError = options.reportError || (() => {});
    const pixelRatio = options.pixelRatio || (() => (typeof devicePixelRatio === 'number' ? devicePixelRatio : 1));
    const createBuffer = options.createBuffer || (() => {
        if (typeof OffscreenCanvas === 'function') return new OffscreenCanvas(CDG_WIDTH, CDG_HEIGHT);
        const buffer = canvas.ownerDocument.createElement('canvas');
        buffer.width = CDG_WIDTH;
        buffer.height = CDG_HEIGHT;
        return buffer;
    });

    let decoder = null;
    let shownUrl = null;
    let wantedUrl = null;
    let running = false;
    let drawnFrame = -2;
    let buffer = null;
    let bufferContext = null;
    let image = null;
    let sizeDirty = true;

    /// The largest whole multiple of the disc's own size that fits the element, so each disc pixel is
    /// the same number of device pixels; the element's CSS fits it to the screen (object-fit: contain),
    /// as the stream's whole-pixel scale is finished by one smooth step.
    function fitCanvas() {
        const width = Math.max(1, (canvas.clientWidth || CDG_WIDTH) * pixelRatio());
        const height = Math.max(1, (canvas.clientHeight || CDG_HEIGHT) * pixelRatio());
        const scale = Math.max(1, Math.floor(Math.min(width / CDG_WIDTH, height / CDG_HEIGHT)));
        if (canvas.width !== CDG_WIDTH * scale) canvas.width = CDG_WIDTH * scale;
        if (canvas.height !== CDG_HEIGHT * scale) canvas.height = CDG_HEIGHT * scale;
        sizeDirty = false;
    }

    function blank() {
        const context = canvas.getContext('2d');
        if (context) context.clearRect(0, 0, canvas.width, canvas.height);
        drawnFrame = -1;
    }

    /// Draws the frame the clock is in; true when it drew (or blanked) something.
    function drawNow() {
        if (!decoder) return false;

        const t = clock();
        // Nothing holds the song (a stream being handed over): keep the last frame up.
        if (t === null || t === undefined || Number.isNaN(t)) return false;

        const f = decoder.frameIndex(t);
        if (f === drawnFrame && !sizeDirty) return false;
        if (sizeDirty) fitCanvas();

        const rgba = decoder.frameAt(t);
        if (!rgba) { blank(); return true; }

        if (!buffer) {
            buffer = createBuffer();
            bufferContext = buffer.getContext('2d');
            image = bufferContext.createImageData(CDG_WIDTH, CDG_HEIGHT);
        }
        image.data.set(rgba);
        bufferContext.putImageData(image, 0, 0);

        const context = canvas.getContext('2d');
        context.clearRect(0, 0, canvas.width, canvas.height);
        context.imageSmoothingEnabled = false;
        context.drawImage(buffer, 0, 0, canvas.width, canvas.height);
        drawnFrame = f;
        return true;
    }

    function tick() {
        if (!running) return;
        try {
            drawNow();
        } catch (e) {
            reportError(`cdg picture: ${e}`);
        }
        requestFrame(tick);
    }

    function start() {
        if (running) return;
        running = true;
        requestFrame(tick);
    }

    function stop() {
        running = false;
    }

    return {
        /// Draws the disc at `url`. A new song's (`keepCurrent` false) takes the last one down at once;
        /// the same song opened again (a key change's new stream) keeps drawing the old bytes until the
        /// new ones are in, so nothing blinks. The same address again changes nothing.
        show(url, { keepCurrent = false } = {}) {
            if (url === wantedUrl) return Promise.resolve(decoder !== null);

            wantedUrl = url;
            if (!keepCurrent) {
                decoder = null;
                shownUrl = null;
                stop();
                blank();
                canvas.hidden = true;
            }

            return Promise.resolve()
                .then(() => fetchBytes(url))
                .then((data) => {
                    if (wantedUrl !== url) return false;

                    decoder = createCdgDecoder(new Uint8Array(data));
                    shownUrl = url;
                    drawnFrame = -2;
                    canvas.hidden = false;
                    start();
                    return true;
                })
                .catch((e) => {
                    if (wantedUrl === url) reportError(`cdg picture: ${url}: ${e}`);
                    return false;
                });
        },

        /// Takes the picture down: a song with none, or the end of the song.
        clear() {
            wantedUrl = null;
            shownUrl = null;
            decoder = null;
            stop();
            blank();
            canvas.hidden = true;
        },

        /// The element changed size: the next frame is fitted again.
        resize() {
            sizeDirty = true;
            drawnFrame = -2;
        },

        drawNow,

        get active() { return decoder !== null; },
        get url() { return shownUrl; },
        get decoder() { return decoder; },
    };
}
