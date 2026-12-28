// A MilkDrop preset (butterchurn, WebGL 2), or one of the host's own drawings (eq-visualizers.js),
// drawn under the words of a song that has nothing of its own to show there. The host decides
// whether and which; this only draws.
//
// One engine for the page's life, built with no audio context of its own: butterchurn binds the
// context it is built with, and every stem song brings a fresh one. The samples are read here from
// whichever tap the song offers and handed to each frame instead. A song with no tap (an encoded
// one on an engine without captureStream, or one a provider plays outside the page) is drawn from
// the levels the host read from its source, rebuilt into samples at the song's own clock.

/// Frames a second. The song comes first: every frame is GPU and main-thread time taken from the
/// decoder, the mixer and the words, and a visualizer at 30 reads as smooth.
const VISUALIZER_FPS = 30;

/// The drawing buffer's ceiling, scaled up to the window by CSS. A MilkDrop picture is soft by
/// nature, and the cost is per pixel.
const VISUALIZER_MAX_WIDTH = 1280;
const VISUALIZER_MAX_HEIGHT = 720;

/// The sample count butterchurn analyzes per frame, and so what each analyzer must be sized to.
const VISUALIZER_SAMPLES = 1024;

/// The host's bands, as SongLevels.cs splits them, in Hz; change one and change the other. 320 and
/// 2800 are butterchurn's own bass/mid/treble splits.
const VISUALIZER_BAND_EDGES = [20, 50, 125, 320, 700, 1400, 2800, 5600, 11025];

/// The rate butterchurn takes handed samples to be at when it was built with no audio context.
const VISUALIZER_SAMPLE_RATE = 44100;

/// One band's tone at its loudest, on the byte scale's ±128. Several at full clip, which only
/// roughens what is already the loudest moment.
const VISUALIZER_TONE_PEAK = 40;

/// A levels track as the host serves it (see SongLevels.cs for the layout), or null.
function parseVisualizerLevels(buffer) {
    const bytes = new Uint8Array(buffer || new ArrayBuffer(0));
    if (bytes.length < 12 || String.fromCharCode(bytes[0], bytes[1], bytes[2], bytes[3]) !== 'KHLV' || bytes[4] !== 1) return null;

    const fps = bytes[5], bands = bytes[6], channels = bytes[7];
    const frames = new DataView(bytes.buffer, bytes.byteOffset, 12).getUint32(8, true);

    if (!fps || !channels || bands !== VISUALIZER_BAND_EDGES.length - 1) return null;
    if (bytes.length !== 12 + frames * bands * channels) return null;

    return { fps, bands, channels, frames, data: bytes.subarray(12) };
}

/// The track's frame a song position falls in; -1 before the song (a lead-in's hold) or past it.
function visualizerLevelsFrame(track, songSeconds) {
    // A typeof check, not `>= 0` alone: null compares as 0, which reads a song nobody is holding.
    if (!track || typeof songSeconds !== 'number' || !(songSeconds >= 0)) return -1;

    const frame = Math.floor(songSeconds * track.fps);
    return frame < track.frames ? frame : -1;
}

const visualizerBandCenters = VISUALIZER_BAND_EDGES.slice(1).map((top, i) => Math.sqrt(top * VISUALIZER_BAND_EDGES[i]));
let visualizerScratch = null;

/// Fills butterchurn's three arrays with one tone per band at that band's level for this song
/// position: its own FFT reads them back as the song's bass, mid and treble. Phases follow the song
/// clock, so the waveform a preset draws moves with the song rather than standing still. Returns
/// false, leaving silence, where the track has nothing.
function synthesizeVisualizerLevels(track, songSeconds, levels) {
    const frame = visualizerLevelsFrame(track, songSeconds);
    const outputs = [levels.timeByteArrayL, levels.timeByteArrayR];

    if (frame < 0) {
        levels.timeByteArray.fill(128);
        for (const out of outputs) out.fill(128);
        return false;
    }

    const length = levels.timeByteArray.length;
    if (!visualizerScratch || visualizerScratch[0].length !== length) {
        visualizerScratch = [new Float32Array(length), new Float32Array(length)];
    }

    const base = frame * track.channels * track.bands;

    for (let channel = 0; channel < 2; channel++) {
        const sum = visualizerScratch[channel];
        const row = base + Math.min(channel, track.channels - 1) * track.bands;
        sum.fill(0);

        for (let band = 0; band < track.bands; band++) {
            const level = track.data[row + band];
            if (level === 0) continue;

            // A byte is a quarter decibel under the band's loudest at 255.
            const amplitude = VISUALIZER_TONE_PEAK * Math.pow(10, (level - 255) / 80);
            const hz = visualizerBandCenters[band];
            const step = 2 * Math.PI * hz / VISUALIZER_SAMPLE_RATE;
            const start = 2 * Math.PI * ((hz * songSeconds) % 1);

            // sin(a + (k+1)s) = 2cos(s)·sin(a + ks) − sin(a + (k−1)s): one multiply a sample.
            const twice = 2 * Math.cos(step);
            let previous = Math.sin(start - step);
            let value = Math.sin(start);

            for (let k = 0; k < length; k++) {
                sum[k] += amplitude * value;
                const next = twice * value - previous;
                previous = value;
                value = next;
            }
        }
    }

    const clip = (v) => Math.max(0, Math.min(255, Math.round(128 + v)));
    for (let k = 0; k < length; k++) {
        const left = visualizerScratch[0][k];
        const right = visualizerScratch[1][k];
        levels.timeByteArrayL[k] = clip(left);
        levels.timeByteArrayR[k] = clip(right);
        levels.timeByteArray[k] = clip((left + right) / 2);
    }

    return true;
}

/// A shipped preset by the name the host sends, or null. Exact: the host holds the same list.
function findVisualizerPreset(presets, name) {
    const found = typeof name === 'string' ? (presets || []).find((p) => p.name === name) : null;
    return found ? found.preset : null;
}

/// The CSS filter for a look's brightness and color, in percent; empty when both are as made.
/// A filter on the canvas rather than a pass in the engine: the compositor applies it for free.
function visualizerFilter(brightness, saturation) {
    const b = Number.isFinite(brightness) ? brightness : 100;
    const s = Number.isFinite(saturation) ? saturation : 100;
    return b === 100 && s === 100 ? '' : `brightness(${b / 100}) saturate(${s / 100})`;
}

/// How far a frame's loudness may be pushed either way: past this the picture only clips or stalls.
const VISUALIZER_MAX_SWING = 8;

/// Scales how far each frame's loudness strays from its own recent average: 1 leaves the sound as
/// heard, 2 doubles every swing in decibels, 0 flattens it to its average. Butterchurn reads each
/// band against its own running average, so a plain gain would cancel out; the swing is what it
/// reacts to. Applied to whatever filled the samples, a live tap or the host's levels alike.
/// `state` carries the running average between frames. Returns the gain applied.
function applyVisualizerSensitivity(levels, sensitivity, state) {
    const all = levels.timeByteArray;
    let sum = 0;
    for (let k = 0; k < all.length; k++) { const d = all[k] - 128; sum += d * d; }
    const rms = Math.sqrt(sum / (all.length || 1));

    // Tracked whatever the setting, so a change mid-song starts from where the song is.
    state.average = state.average === undefined || state.average === null ? rms : state.average * 0.95 + rms * 0.05;

    // Silence has no swing to scale, and an average of nothing would divide by zero.
    if (sensitivity === 1 || !(rms >= 0.5) || !(state.average >= 0.5)) return 1;

    const gain = Math.min(VISUALIZER_MAX_SWING, Math.max(1 / VISUALIZER_MAX_SWING, Math.pow(rms / state.average, sensitivity - 1)));
    for (const array of [levels.timeByteArray, levels.timeByteArrayL, levels.timeByteArrayR]) {
        for (let k = 0; k < array.length; k++) {
            array[k] = Math.max(0, Math.min(255, Math.round(128 + (array[k] - 128) * gain)));
        }
    }

    return gain;
}

/// The drawing buffer for a canvas shown at this size: its shape, no bigger than the ceiling.
function visualizerBufferSize(width, height) {
    const w = Math.max(1, Math.round(width || 0));
    const h = Math.max(1, Math.round(height || 0));
    const scale = Math.min(1, VISUALIZER_MAX_WIDTH / w, VISUALIZER_MAX_HEIGHT / h);

    return { width: Math.max(1, Math.round(w * scale)), height: Math.max(1, Math.round(h * scale)) };
}

/// Listens to one node without changing where its sound goes: a fan-out to analyzers that lead
/// nowhere, so what reaches the speakers is untouched.
function createVisualizerTap(context, node) {
    const analyzer = () => {
        const a = context.createAnalyser();
        a.fftSize = VISUALIZER_SAMPLES;
        a.smoothingTimeConstant = 0;
        return a;
    };

    const both = analyzer();
    const left = analyzer();
    const right = analyzer();
    const splitter = context.createChannelSplitter(2);

    node.connect(both);
    node.connect(splitter);
    splitter.connect(left, 0);
    splitter.connect(right, 1);

    return {
        context,
        node,
        read(levels) {
            both.getByteTimeDomainData(levels.timeByteArray);
            left.getByteTimeDomainData(levels.timeByteArrayL);
            right.getByteTimeDomainData(levels.timeByteArrayR);
        },
        /// The mix's spectrum into `bytes` (half the sample count long), for the built-in bars.
        readSpectrum(bytes) {
            both.getByteFrequencyData(bytes);
            return { bytes, binHz: context.sampleRate / VISUALIZER_SAMPLES, minDb: both.minDecibels, maxDb: both.maxDecibels };
        },
        disconnect() {
            // Only this tap's own branches: the node's route to the speakers stays.
            try { node.disconnect(both); } catch { /* context already closed */ }
            try { node.disconnect(splitter); } catch { /* context already closed */ }
        },
    };
}

/// `engine` is butterchurn and `presets` the curated list; both are passed in so the logic here
/// can be exercised without WebGL. `eqCanvas` is a second canvas for the host's own drawings
/// (eq-visualizers.js): a canvas holds one kind of context for life, and butterchurn's is WebGL.
/// `clock` answers the song position in seconds (null when nothing holds the song), for the host
/// levels to be read at. `fetchPreset` answers an imported preset's URL with its parsed file.
/// `videoEl` is a <video> for a library video drawn in place of either, muted and looping.
function createVisualizer(canvas, { engine, presets, reportError, frame, cancelFrame, now, clock: songClock, fetchPreset, eqCanvas, createEq, videoEl }) {
    const requestFrame = frame || ((cb) => window.requestAnimationFrame(cb));
    const cancel = cancelFrame || ((id) => window.cancelAnimationFrame(id));
    const clock = now || (() => performance.now());
    const fetchJson = fetchPreset || ((url) => fetch(url).then((r) => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`)))));

    let viz = null;
    let broken = false;
    // The built-in renderer, and whether what is shown is one of its styles rather than a preset.
    let eq = null;
    let builtIn = false;
    let video = false;
    let spectrum = null;
    // What is drawn (the preset's name or URL) and what was last asked for, which a slow fetch
    // must not overtake.
    let shownKey = null;
    let wantedKey = null;
    let sensitivity = 1;
    let look = {};
    const swing = {};
    let frozen = false;
    let handle = null;
    let lastFrameAt = -Infinity;
    let tap = null;
    let track = null;

    // Silence is 128 on this scale, so a song with no tap still draws, just without the beat.
    const levels = {
        timeByteArray: new Uint8Array(VISUALIZER_SAMPLES).fill(128),
        timeByteArrayL: new Uint8Array(VISUALIZER_SAMPLES).fill(128),
        timeByteArrayR: new Uint8Array(VISUALIZER_SAMPLES).fill(128),
    };

    function silence() {
        levels.timeByteArray.fill(128);
        levels.timeByteArrayL.fill(128);
        levels.timeByteArrayR.fill(128);
    }

    function sizeBuffer(target = canvas) {
        const size = visualizerBufferSize(target.clientWidth || window.innerWidth, target.clientHeight || window.innerHeight);
        if (target.width === size.width && target.height === size.height) return null;

        target.width = size.width;
        target.height = size.height;
        return size;
    }

    /// Built on first use like the engine; needs no WebGL, so it draws where butterchurn cannot.
    function ensureEq() {
        if (eq || !eqCanvas) return eq;

        try {
            sizeBuffer(eqCanvas);
            eq = (createEq || createEqVisualizer)(eqCanvas);
            eq.setOptions(look);
        } catch (e) {
            reportError(`visualizer built-in: ${e}`);
        }

        return eq;
    }

    /// Built on first use, never at page load: a venue that never turns it on pays nothing.
    function ensureEngine() {
        if (viz || broken) return viz;

        try {
            const size = sizeBuffer() || { width: canvas.width, height: canvas.height };
            viz = engine.createVisualizer(null, canvas, { width: size.width, height: size.height, pixelRatio: 1, textureRatio: 1 });
        } catch (e) {
            // No WebGL 2 here: the song plays over black, as it would with the setting off.
            broken = true;
            reportError(`visualizer: ${e}`);
        }

        return viz;
    }

    function running() {
        return !video && (builtIn ? eq !== null : viz !== null) && shownKey !== null && !frozen;
    }

    function schedule() {
        if (handle === null && running()) handle = requestFrame(tick);
    }

    function unschedule() {
        if (handle === null) return;
        cancel(handle);
        handle = null;
    }

    // rAF rather than a timer: it stops while the window is hidden, which is the pause wanted here.
    function tick() {
        handle = null;
        if (!running()) return;

        schedule();

        // A small allowance so a 60Hz display lands on every second frame rather than drifting.
        const at = clock();
        if (at - lastFrameAt < 1000 / VISUALIZER_FPS - 4) return;
        lastFrameAt = at;

        try {
            const at = songClock ? songClock() : null;
            if (tap) tap.read(levels);
            else if (track) synthesizeVisualizerLevels(track, at, levels);
            const gain = applyVisualizerSensitivity(levels, sensitivity, swing);

            if (builtIn) eq.draw(eqFeed(at, gain));
            else viz.render({ audioLevels: levels });
        } catch (e) {
            reportError(`visualizer frame: ${e}`);
            hide();
        }
    }

    /// What the built-in styles draw from this frame: the samples as filled, and the spectrum from
    /// a tap or, without one, the host's bands at the song's frame. The sensitivity's gain on the
    /// samples is passed on in dB, since the bars are drawn on a dB scale.
    function eqFeed(at, gain) {
        const feed = {
            timeDomain: levels.timeByteArray, left: levels.timeByteArrayL, right: levels.timeByteArrayR,
            gainDb: gain > 0 ? 20 * Math.log10(gain) : 0, spectrum: null, bands: null,
        };

        if (tap && tap.readSpectrum) {
            if (!spectrum) spectrum = new Uint8Array(VISUALIZER_SAMPLES / 2);
            feed.spectrum = tap.readSpectrum(spectrum);
        } else if (!tap && track) {
            const frameAt = visualizerLevelsFrame(track, at);
            if (frameAt >= 0) {
                const row = frameAt * track.channels * track.bands;
                const second = Math.min(1, track.channels - 1) * track.bands;
                feed.bands = {
                    left: track.data.subarray(row, row + track.bands),
                    right: track.data.subarray(row + second, row + second + track.bands),
                    edges: VISUALIZER_BAND_EDGES,
                };
            }
        }

        return feed;
    }

    function playVideo() {
        // AbortError is a load superseding the play (a new URL, or the hide), not a failure.
        videoEl.play().catch((e) => { if (e && e.name !== 'AbortError') reportError(`visualizer video: ${e}`); });
    }

    function stopVideo() {
        video = false;
        if (!videoEl || !videoEl.hasAttribute('src')) { if (videoEl) videoEl.hidden = true; return; }

        videoEl.pause();
        videoEl.removeAttribute('src');
        // Drops the decoder and the connection; removing src alone keeps the last file loaded.
        videoEl.load();
        videoEl.hidden = true;
    }

    function hide() {
        shownKey = null;
        wantedKey = null;
        builtIn = false;
        unschedule();
        stopVideo();
        canvas.hidden = true;
        if (eqCanvas) eqCanvas.hidden = true;
    }

    /// The same URL again keeps it playing where it is, so a key change's reload does not restart it.
    function showVideo(url) {
        const key = `video:${url}`;
        if (!videoEl) { reportError('visualizer video: no element'); hide(); return false; }

        unschedule();
        builtIn = false;
        canvas.hidden = true;
        if (eqCanvas) eqCanvas.hidden = true;

        if (key !== shownKey) {
            videoEl.muted = true;
            videoEl.src = url;
            videoEl.currentTime = 0;
        }

        shownKey = key;
        video = true;
        videoEl.hidden = false;
        if (!frozen) playVideo();
        return true;
    }

    function showPreset(key, preset) {
        if (video) stopVideo();
        if (key !== shownKey || builtIn) {
            try { viz.loadPreset(preset, 0); } catch (e) { reportError(`visualizer preset: ${e}`); hide(); return false; }
        }

        shownKey = key;
        builtIn = false;
        if (eqCanvas) eqCanvas.hidden = true;
        canvas.hidden = false;
        schedule();
        return true;
    }

    function showBuiltIn(name) {
        const key = `builtin:${name}`;
        if (!ensureEq() || !eq.setStyle(name)) {
            reportError(`visualizer built-in: none called ${name}`);
            hide();
            return false;
        }

        if (video) stopVideo();
        shownKey = key;
        builtIn = true;
        canvas.hidden = true;
        eqCanvas.hidden = false;
        schedule();
        return true;
    }

    const api = {
        /// Shows a shipped preset by `presetName` or an imported one from `presetUrl`, answering
        /// whether it is up. The same one again leaves the picture running, so a rebuild at a new
        /// key does not restart it. One that cannot be found or read leaves black. A `videoUrl` plays
        /// that video from its start instead, unless it is the one already playing.
        show({ presetName, presetUrl, builtIn: style, videoUrl } = {}) {
            if (videoUrl) {
                wantedKey = `video:${videoUrl}`;
                return Promise.resolve(showVideo(videoUrl));
            }

            if (style) {
                wantedKey = `builtin:${style}`;
                return Promise.resolve(showBuiltIn(style));
            }

            const key = presetUrl || presetName || null;
            wantedKey = key;
            if (!key || !ensureEngine()) { hide(); return Promise.resolve(false); }

            if (key === shownKey && !builtIn && !video) return Promise.resolve(showPreset(key, null));

            if (!presetUrl) {
                const preset = findVisualizerPreset(presets, presetName);
                if (!preset) { reportError(`visualizer preset: none called ${presetName}`); hide(); return Promise.resolve(false); }
                return Promise.resolve(showPreset(key, preset));
            }

            return Promise.resolve()
                .then(() => fetchJson(presetUrl))
                .then((preset) => (wantedKey === key ? showPreset(key, preset) : false))
                .catch((e) => {
                    if (wantedKey === key) { reportError(`visualizer preset ${presetUrl}: ${e}`); hide(); }
                    return false;
                });
        },

        /// How it is drawn: brightness and color in percent, sensitivity in percent of the swing.
        /// The built-in styles also take a bar count and a color scheme; a preset ignores them.
        setLook({ brightness, saturation, sensitivity: react, barCount, colorScheme, color, venuePalette } = {}) {
            canvas.style.filter = visualizerFilter(brightness, saturation);
            if (eqCanvas) eqCanvas.style.filter = canvas.style.filter;
            if (videoEl) videoEl.style.filter = canvas.style.filter;
            sensitivity = Number.isFinite(react) ? Math.max(0, react) / 100 : 1;
            look = { barCount, colorScheme, color, palette: venuePalette };
            if (eq) eq.setOptions(look);
        },

        hide,

        /// Paused, the last frame holds: motion under a stopped song reads as the song still going.
        freeze(value) {
            frozen = value === true;
            if (video) { if (frozen) videoEl.pause(); else playVideo(); return; }
            if (frozen) unschedule(); else schedule();
        },

        /// Listens to `source` ({ context, node }), or to nothing. The same node twice keeps the tap.
        setAudio(source) {
            if (tap && source && tap.context === source.context && tap.node === source.node) return;

            if (tap) tap.disconnect();
            tap = null;
            silence();

            if (!source) return;

            try { tap = createVisualizerTap(source.context, source.node); } catch (e) { reportError(`visualizer tap: ${e}`); }
        },

        /// The host's levels for the song (parseVisualizerLevels), or null. Drawn from only while no
        /// tap is listening: a tap hears the room itself.
        setLevels(levelsTrack) {
            track = levelsTrack || null;
            if (!tap) silence();
        },

        /// Re-sizes the drawing buffer to the window; a no-op until something is drawn.
        resize() {
            if (eq) sizeBuffer(eqCanvas);
            if (!viz) return;

            const size = sizeBuffer();
            if (size) viz.setRendererSize(size.width, size.height, { pixelRatio: 1, textureRatio: 1 });
        },

        get active() { return shownKey !== null; },
        get running() { return running(); },
        get presetName() { return shownKey; },
        get sensitivity() { return sensitivity; },
        get listening() { return tap !== null; },
        get hostLevels() { return track !== null; },
        get builtIn() { return builtIn; },
        get video() { return video; },
    };

    return api;
}
