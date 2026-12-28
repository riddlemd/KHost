// This computer's own sound, captured by the screen process (Windows only) and sent here in chunks, so
// the idle visualization and the "Up next" card's hear break music another app plays (Spotify, YouTube
// Music). The node it hands out leads only to the visualizer's analyzers, never to the speakers.

/// How far past the context's clock a chunk is first scheduled: room for one late message.
const SYSTEM_AUDIO_LEAD_SECONDS = 0.06;

/// A schedule running further ahead than this starts again at the lead, so the picture never lags the room.
const SYSTEM_AUDIO_MAX_AHEAD_SECONDS = 0.3;

/// A chunk's samples (little-endian 16-bit, left and right interleaved, in base64) as floats per channel.
function decodeSystemAudioChunk(data, decodeBase64) {
    const bytes = decodeBase64(String(data || ''));
    const frames = Math.floor(bytes.length / 4);
    const view = new DataView(bytes.buffer, bytes.byteOffset, frames * 4);
    const left = new Float32Array(frames);
    const right = new Float32Array(frames);

    for (let i = 0; i < frames; i++) {
        left[i] = view.getInt16(i * 4, true) / 32768;
        right[i] = view.getInt16(i * 4 + 2, true) / 32768;
    }

    return { left, right };
}

function systemAudioBase64(text) {
    const binary = atob(text);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
}

/// `createContext` makes the audio context (built on first use, so a screen that never hears the
/// computer has none); `send` reaches the screen process; `onChange` is told when what `listen` hands
/// out changes (it became available or not, or a wake rebuilt the context).
function createSystemAudio({ createContext, send, reportError = () => {}, decodeBase64 = systemAudioBase64 }) {
    let available = false;
    let listening = false;
    let context = null;
    let node = null;
    let nextAt = 0;
    const watchers = [];

    function ensureContext() {
        if (context) return context;

        try {
            context = createContext();
            // Fed by buffer sources and read by analyzers; never connected to the speakers.
            node = context.createGain();
            Promise.resolve(context.resume && context.resume()).catch(() => {});
        } catch (e) {
            reportError(`system audio: ${e}`);
            context = null;
            node = null;
        }

        return context;
    }

    function changed() {
        for (const watch of watchers) watch();
    }

    function release() {
        if (!listening) return;

        listening = false;
        send({ type: 'system-audio-listen', listen: false });
    }

    return {
        get available() { return available; },
        get listening() { return listening; },

        /// The screen process saying whether it can listen: the host allows it, this is Windows and the
        /// output device can be read. Going away lets go first, so the page falls back at once.
        setAvailable(message) {
            const now = message && message.available === true;
            if (now === available) return;

            available = now;
            if (!available) release();
            changed();
        },

        onChange(watch) { watchers.push(watch); },

        /// The node to listen to ({ context, node }), asking the screen process to start; null when
        /// it can't. Asked again while listening, it hands back the same node and asks again: the screen
        /// process forgets the ask when a song plays, even one the page never drew.
        listen() {
            if (!available || !ensureContext()) return null;

            if (!listening) {
                listening = true;
                nextAt = 0;
            }

            send({ type: 'system-audio-listen', listen: true });
            return { context, node };
        },

        release,

        /// One chunk, played into the node just after the last so the analyzers hear it in order.
        receive(message) {
            if (!listening || !context || !message) return;

            const rate = Number(message.rate);
            if (!(rate > 0)) return;

            try {
                const { left, right } = decodeSystemAudioChunk(message.data, decodeBase64);
                if (left.length === 0) return;

                const buffer = context.createBuffer(2, left.length, rate);
                buffer.getChannelData(0).set(left);
                buffer.getChannelData(1).set(right);

                const source = context.createBufferSource();
                source.buffer = buffer;
                source.connect(node);

                const now = context.currentTime;
                if (nextAt < now || nextAt > now + SYSTEM_AUDIO_MAX_AHEAD_SECONDS) nextAt = now + SYSTEM_AUDIO_LEAD_SECONDS;
                source.start(nextAt);
                nextAt += left.length / rate;
            } catch (e) {
                reportError(`system audio chunk: ${e}`);
            }
        },

        /// A context that lived through a sleep can run on and play nothing: a fresh one is built and
        /// whoever listens is told to take the new node.
        rebuildAfterWake() {
            if (!context) return;

            const dead = context;
            context = null;
            node = null;
            try { Promise.resolve(dead.close()).catch(() => {}); } catch { /* already closed */ }
            if (listening) changed();
        },
    };
}
