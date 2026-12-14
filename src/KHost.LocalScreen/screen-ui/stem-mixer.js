// Plays a song as its separate stems, mixed here, instead of one stream the host already mixed.
//
// Why the page rather than the host: the host's mix is compiled into an ffmpeg filter graph, so
// moving one voice means a new encode and reopening the stream at the playhead. Here it is a gain.
//
// Why decoded buffers rather than one media element per stem: measured, elements will not hold
// together. Three of them on this engine sat 100-350ms apart and drifted further the longer the
// song ran, with the trailing ones pinned at the fastest correction available and still losing
// ground — the stems each keep their own media clock and nothing makes them agree. Sources
// scheduled against a single AudioContext clock share one clock by construction and cannot drift
// at all. The cost is the whole song resident as PCM and about a second of decoding at load.

/// Enough for every stem to be scheduled before the first is due to sound.
const START_LEAD_SECONDS = 0.12;

/// How long the mix takes to come up from silence when sources start, and to go back to it
/// before they stop. A source started or stopped mid-waveform is a step in the signal, which is
/// a click; this is short enough to hear as instant and long enough not to be one.
const EDGE_FADE_SECONDS = 0.015;

/// How long a level change takes to land. A step in a playing mix clicks the same way a start does.
const LEVEL_RAMP_SECONDS = 0.015;

/// Short version (Beta: short mode): the equal-power crossfade at each seam, and the fade-in of a
/// trimmed intro. The host's ShortModeRules holds the same numbers (a host test fails if they
/// drift); the rules were approved by ear with them.
const SHORT_CROSSFADE_SECONDS = 0.12;
const SHORT_INTRO_FADE_SECONDS = 0.5;

/// Equal-power: the two halves of a seam always sum to the same loudness, so it never dips.
const SHORT_CROSSFADE_POINTS = 32;
const SHORT_CROSSFADE_IN = Float32Array.from({ length: SHORT_CROSSFADE_POINTS }, (_, i) => Math.sin((i / (SHORT_CROSSFADE_POINTS - 1)) * Math.PI / 2));
const SHORT_CROSSFADE_OUT = Float32Array.from({ length: SHORT_CROSSFADE_POINTS }, (_, i) => Math.cos((i / (SHORT_CROSSFADE_POINTS - 1)) * Math.PI / 2));

// One output for the screen's whole life. Opening an AudioContext opens an output stream, and on
// Windows that wakes the audio endpoint, which many laptop codecs answer with an audible pop — so
// a context per song popped at the top of every song.
let sharedStemContext = null;

/// The screen's context, opened on first use and again only once closed. A suspended or
/// interrupted one is asked to resume rather than replaced, since replacing it is the pop.
function stemAudioContext() {
    if (!sharedStemContext || sharedStemContext.state === 'closed') {
        sharedStemContext = new AudioContext();
    }

    if (sharedStemContext.state !== 'running') {
        try { Promise.resolve(sharedStemContext.resume()).catch(() => {}); } catch { /* retried on play */ }
    }

    return sharedStemContext;
}

/// Lets go of `context` as the shared one, so the next mixer opens a fresh context. Only for a
/// wake: a context that lived through a sleep can read 'running' and play nothing, so resuming
/// it is no help. Returns whether it was the shared one.
function retireStemAudioContext(context) {
    if (!context || sharedStemContext !== context) return false;

    sharedStemContext = null;
    return true;
}

/// Whether a stem-volume message is for this stem. Voices compare exactly, and a missing voice
/// on either side is the same as null — the host omits it for a stem no singer is named on.
function stemMatches(stem, role, voice) {
    return stem.role === role && (stem.voice ?? null) === (voice ?? null);
}

function clampLevel(value) {
    return Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 1;
}

/// The whole song's level, percent of the file's own (0-200, the host's range) as a gain.
function songLevel(percent) {
    return Number.isFinite(percent) ? Math.max(0, Math.min(200, percent)) / 100 : 1;
}

/// Just under full scale, as the host's encode holds a boost (HlsArguments.SongVolumeLimit).
const SONG_LIMIT_DB = 20 * Math.log10(0.977);

/// Mixes stems into one voice the rest of the page can drive like a single media element.
///
/// The returned object is deliberately shaped like one — `currentTime`, `play`, `pause`,
/// `readyState`, `src` — because the transport, the drift correction and the lyrics clock all
/// address whatever `target()` hands them, and none of them should learn what a stem is.
///
/// `startOffsetSeconds` is where the stream this replaces would have begun. The stems are always
/// the whole song from zero, so everything exposed here is shifted back by it and the rest of the
/// page goes on reading stream-relative time.
///
/// `volume` is the room's level. The venue sends it only on connect and on an edit, so a mix
/// that started at unity would play every song after the first at full level.
///
/// `buffers`, one per stem where given, are stems a mix before this one already decoded (a wake's
/// rebuild): those are played as they are rather than downloaded and decoded again.
///
/// `pieces`, when given, is a short version (Beta: short mode): the parts of the song to play, in
/// song seconds, back to back with a crossfade at each seam. Everything this exposes is then short
/// time — the position, the length, a seek — because the host sends the words already moved onto
/// it. `retime` swaps the pieces mid-song when the host switches a cut not yet reached (or jumps
/// to its seam when the song is already inside it).
///
/// `songVolume` is the file's own level as the host remembers it, percent (0-200): a gain on the
/// summed voices, through a limiter while above 100 so a boost is held rather than clipped.
function createStemMixer(stems, startOffsetSeconds, reportError, volume = 1, buffers = null, pieces = null, songVolume = 100) {
    const ctx = stemAudioContext();

    // The room's level and the stop fade. What the visualiser taps, so it hears what the room does.
    const master = ctx.createGain();
    master.gain.setValueAtTime(clampLevel(volume), ctx.currentTime);
    master.connect(ctx.destination);

    // The start and stop envelope, in series before the master rather than on it: the two then
    // multiply, so neither a level change nor the stop fade can cancel an edge or be cancelled by one.
    const edge = ctx.createGain();
    edge.gain.setValueAtTime(0, ctx.currentTime);

    const parts = stems.map((stem, index) => {
        const gain = ctx.createGain();
        gain.gain.value = levelOf(stem);
        gain.connect(edge);

        // The level as the host last set it, kept so a rebuilt mix can start where this one is.
        // A decoded buffer belongs to no context, so one carried over plays here as it is.
        return { stem, gain, buffer: (buffers && buffers[index]) || null, source: null, volume: stem.volume };
    });

    // The song's level, after the voices are summed and before the room's level and the stop fade.
    // Made after the stems, so every node before it keeps its place.
    const song = ctx.createGain();
    let songPercent = Number.isFinite(songVolume) ? Math.max(0, Math.min(200, songVolume)) : 100;
    song.gain.setValueAtTime(songLevel(songPercent), ctx.currentTime);
    edge.connect(song);

    // Opened only for a boost, and in the path only while there is one: at or under 100 nothing
    // can clip, and a compressor left in would still colour the loudest peaks.
    let limiter = null;
    let limited = null;

    function routeSong() {
        const wanted = songPercent > 100 && typeof ctx.createDynamicsCompressor === 'function';
        if (wanted === limited) return;

        try { song.disconnect(); } catch { /* not yet connected */ }

        if (wanted) {
            if (!limiter) {
                limiter = ctx.createDynamicsCompressor();
                limiter.threshold.value = SONG_LIMIT_DB;
                limiter.knee.value = 0;
                limiter.ratio.value = 20;
                limiter.attack.value = 0.003;
                limiter.release.value = 0.1;
                limiter.connect(master);
            }
            song.connect(limiter);
        } else {
            song.connect(master);
        }

        limited = wanted;
    }

    routeSong();

    // Song seconds, absolute. Where the mix sits when it is not running, and what it was started
    // from when it is; `startedAt` is the context clock reading it began against.
    let position = startOffsetSeconds;
    let startedAt = null;
    let decoded = false;

    // Whether the host's last word was play or pause, and the start a play is waiting on, if any.
    let wanted = false;
    let starting = null;

    // The short version's pieces and where each starts in short time; null plays the song as it is.
    // In that mode `position` is short time, and `groups` are the sources of each scheduled piece.
    let shortStarts = null;
    let groups = [];
    pieces = takePieces(pieces);

    // Aborted by destroy(): a song taken down mid-download stops fetching and decoding PCM it
    // will never play, just as the next song starts its own.
    const abandoned = new AbortController();

    const ready = decodeAll(abandoned.signal).catch((e) => {
        if (!abandoned.signal.aborted) reportError(`stems: ${e}`);
        throw e;
    });

    // Awaited only by play(): a mix taken down unplayed must not leave its failure unhandled.
    ready.catch(() => {});

    function takePieces(next) {
        if (!Array.isArray(next) || next.length === 0) { shortStarts = null; return null; }

        const taken = next.map((piece) => ({ from: Number(piece.from), to: Number(piece.to) }));
        shortStarts = [0];
        for (let i = 1; i < taken.length; i++) shortStarts.push(shortStarts[i - 1] + (taken[i - 1].to - taken[i - 1].from));
        return taken;
    }

    /// How long the short version runs: never past the end of the audio itself.
    function shortLength() {
        const last = pieces.length - 1;
        const end = decoded ? Math.min(pieces[last].to, longest()) : pieces[last].to;
        return shortStarts[last] + Math.max(0, end - pieces[last].from);
    }

    /// The piece playing at short time `at`: the last one starting at or before it.
    function pieceAt(at) {
        let i = pieces.length - 1;
        while (i > 0 && shortStarts[i] > at) i--;
        return i;
    }

    function toSong(at) {
        const i = pieceAt(Math.max(0, at));
        return pieces[i].from + (Math.max(0, at) - shortStarts[i]);
    }

    /// Inside a cut, or before a trimmed intro, is the seam it became.
    function toShort(song) {
        for (let i = 0; i < pieces.length; i++) {
            if (song < pieces[i].from) return shortStarts[i];
            if (song <= pieces[i].to || i === pieces.length - 1) return shortStarts[i] + (song - pieces[i].from);
        }
        return song;
    }

    /// Plays piece `index` from song second `from` starting at context time `begin`, fading in when
    /// it lands on a seam and out at its own end unless it is the last.
    function startGroup(index, from, begin, fadeIn) {
        const last = index === pieces.length - 1;
        const seamAt = begin + (pieces[index].to - from);
        const group = { index, begin, members: [] };

        for (const part of parts) {
            if (!part.buffer || from >= part.buffer.duration) continue;

            const gain = ctx.createGain();
            gain.connect(part.gain);

            const source = ctx.createBufferSource();
            source.buffer = part.buffer;
            source.connect(gain);

            if (fadeIn) {
                gain.gain.setValueAtTime(0, begin);
                gain.gain.setValueCurveAtTime(SHORT_CROSSFADE_IN, begin, SHORT_CROSSFADE_SECONDS);
            }

            source.start(begin, from);

            if (!last) {
                gain.gain.setValueCurveAtTime(SHORT_CROSSFADE_OUT, seamAt, SHORT_CROSSFADE_SECONDS);
                source.stop(seamAt + SHORT_CROSSFADE_SECONDS);
            }

            group.members.push({ source, gain });
        }

        return group;
    }

    /// Every piece from `index` on, the first from song second `from`, the first sounding at `begin`.
    function schedulePieces(index, from, begin, fadeInFirst) {
        const shortFrom = shortStarts[index] + (from - pieces[index].from);

        for (let k = index; k < pieces.length; k++) {
            groups.push(k === index
                ? startGroup(k, from, begin, fadeInFirst)
                : startGroup(k, pieces[k].from, begin + (shortStarts[k] - shortFrom), true));
        }
    }

    function releaseGroup(group, at) {
        for (const { source, gain } of group.members) {
            source.onended = () => {
                try { source.disconnect(); } catch { /* already gone */ }
                try { gain.disconnect(); } catch { /* already gone */ }
            };
            try { source.stop(at); } catch { try { source.disconnect(); } catch { /* already gone */ } }
        }
    }

    /// The music is the reference and carries no level of its own; the voices ride against it.
    function levelOf(stem) {
        return stem.role === 'Music' ? 1 : Math.max(0, Math.min(100, stem.volume)) / 100;
    }

    async function decodeAll(signal) {
        await Promise.all(parts.map(async (part) => {
            if (part.buffer) return;

            const response = await fetch(part.stem.url, { signal });
            if (!response.ok) throw new Error(`${part.stem.url} answered ${response.status}`);

            // decodeAudioData detaches what it is given, so each stem needs its own bytes.
            const bytes = await response.arrayBuffer();
            signal.throwIfAborted();
            const buffer = await ctx.decodeAudioData(bytes);

            // A decode cannot be aborted; one landing after destroy() is dropped, not kept.
            signal.throwIfAborted();
            part.buffer = buffer;
        }));

        decoded = true;
    }

    /// Moves a level over LEVEL_RAMP_SECONDS from wherever it is now, never in one step.
    function rampLevel(param, to) {
        const now = ctx.currentTime;
        param.cancelScheduledValues(now);
        param.setValueAtTime(param.value, now);
        param.linearRampToValueAtTime(to, now + LEVEL_RAMP_SECONDS);
    }

    /// The song position now, from the context clock while running and from the mark when not.
    function songTime() {
        if (startedAt === null) return position;

        // The start lead is not song time: reported, it reads as a playhead before zero.
        return position + Math.max(0, ctx.currentTime - startedAt);
    }

    /// Started is not sounding: a suspended or interrupted context freezes its clock and plays
    /// nothing, and reporting that as playing pins the host's playhead to wherever it froze.
    function sounding() {
        return startedAt !== null && ctx.state === 'running';
    }

    function longest() {
        return parts.reduce((most, part) => Math.max(most, part.buffer ? part.buffer.duration : 0), 0);
    }

    /// Every stem started against one instant on one clock, which is what makes them stay together.
    function startSources(from) {
        const when = ctx.currentTime + START_LEAD_SECONDS;

        if (pieces) {
            const index = pieceAt(from);
            schedulePieces(index, pieces[index].from + (from - shortStarts[index]), when, false);

            // A trimmed intro comes up gently from the top; anywhere else is the click-guard edge.
            const rise = from <= 0 && pieces[0].from > 0 ? SHORT_INTRO_FADE_SECONDS : EDGE_FADE_SECONDS;
            edge.gain.cancelScheduledValues(when);
            edge.gain.setValueAtTime(0, when);
            edge.gain.linearRampToValueAtTime(1, when + rise);

            position = from;
            startedAt = when;
            return;
        }

        for (const part of parts) {
            if (!part.buffer) continue;

            const source = ctx.createBufferSource();
            source.buffer = part.buffer;
            source.connect(part.gain);

            // Past the end of this stem there is nothing to schedule; a shorter stem simply stops.
            if (from < part.buffer.duration) source.start(when, from);

            part.source = source;
        }

        // From `when` on only: a seek has just scheduled the old sources' fade-out before it.
        edge.gain.cancelScheduledValues(when);
        edge.gain.setValueAtTime(0, when);
        edge.gain.linearRampToValueAtTime(1, when + EDGE_FADE_SECONDS);

        position = from;
        startedAt = when;
    }

    /// Rides the envelope to silence and stops every source once it is there. Returns at once:
    /// the mix reads as stopped now, and the sound ends a few milliseconds later on the audio clock.
    function stopSources() {
        const now = ctx.currentTime;
        const silentAt = now + EDGE_FADE_SECONDS;

        edge.gain.cancelScheduledValues(now);
        edge.gain.setValueAtTime(edge.gain.value, now);
        edge.gain.linearRampToValueAtTime(0, silentAt);

        for (const group of groups) releaseGroup(group, silentAt);
        groups = [];

        for (const part of parts) {
            if (!part.source) continue;

            const source = part.source;
            part.source = null;

            // Disconnected once it has finished: cut loose now, it would stop mid-waveform after all.
            source.onended = () => { try { source.disconnect(); } catch { /* already gone */ } };
            try { source.stop(silentAt); } catch { try { source.disconnect(); } catch { /* already gone */ } }
        }
    }

    return {
        /// True so the lyrics clock counts this as something holding the song; it guards on a
        /// source being present and a bare mixer has no `src` of its own.
        src: 'stems:',

        /// Nothing to play until the stems are decoded, and everything once they are. The drift
        /// loop reads this before trusting the time below; the lyrics clock does not need to.
        get readyState() { return decoded ? 4 : 0; },

        /// The decoded length, which is exact — unlike a media element's, which this engine
        /// estimates from a nominal bitrate and reads minutes long on a variable-rate stem.
        get duration() { return Math.max(0, (pieces ? shortLength() : longest()) - startOffsetSeconds); },

        get paused() { return !sounding(); },

        /// Started and run past its longest stem. The context clock runs on past the last sample,
        /// so without this a finished mix reads as playing forever.
        get ended() { return startedAt !== null && songTime() >= (pieces ? shortLength() : longest()); },

        /// What the room hears, after the level and any fade, for a visualiser to listen to.
        /// A tap fans out from it; the route to the speakers is left as it is.
        analysisSource() { return { context: ctx, node: master }; },

        /// Carried on the state report, so a mix stalled on its context shows in a debug log.
        get audioState() { return ctx.state; },

        /// Never mid-seek: a seek here is arithmetic and a fresh set of sources, not a fetch.
        get seeking() { return false; },

        get currentTime() { return songTime() - startOffsetSeconds; },
        set currentTime(value) {
            const to = Math.max(0, value + startOffsetSeconds);

            if (startedAt === null) { position = to; return; }

            stopSources();
            startSources(to);
        },

        /// The song's own level, percent of the file's; moved with a ramp, so it never clicks.
        get songVolume() { return songPercent; },

        setSongVolume(percent) {
            songPercent = Number.isFinite(percent) ? Math.max(0, Math.min(200, percent)) : 100;
            routeSong();
            rampLevel(song.gain, songLevel(songPercent));
        },

        get volume() { return master.gain.value; },
        set volume(value) {
            // A fade still scheduled would win over a bare `.value`, pulling a resumed song down.
            rampLevel(master.gain, clampLevel(value));
        },

        /// Rides the whole mix down to silence on the context clock, from wherever it is now.
        /// Scheduled rather than stepped from a timer, so it keeps time with the audio it fades.
        fadeOut(ms) {
            const now = ctx.currentTime;
            const from = master.gain.value;

            master.gain.cancelScheduledValues(now);
            master.gain.setValueAtTime(from, now);
            master.gain.linearRampToValueAtTime(0, now + Math.max(0, ms) / 1000);
        },

        get playbackRate() { return 1; },
        set playbackRate(_) { /* the stems play at written speed; the host retimes with ffmpeg */ },

        async play() {
            wanted = true;

            // Started but not sounding: a retry or the host's next play resumes the context.
            if (startedAt !== null) {
                await ctx.resume();
                return;
            }

            // One start however many plays arrive while the stems load: each would otherwise start
            // the song again on top of itself once they landed.
            starting ??= (async () => {
                try {
                    await ready;
                    await ctx.resume();

                    // A pause landing while the stems loaded wins: the host asked for silence last.
                    if (wanted && startedAt === null) startSources(position);
                } finally {
                    starting = null;
                }
            })();

            await starting;
        },

        pause() {
            wanted = false;
            if (startedAt === null) return;

            const at = songTime();
            stopSources();
            startedAt = null;
            position = Math.min(at, pieces ? shortLength() : longest());
        },

        /// Moves one voice without re-encoding anything, which is the point of mixing here.
        /// A null voice moves only stems carrying none: a named singer's lead has its own level.
        setStemVolume(role, voice, volume) {
            let moved = 0;

            for (const part of parts) {
                if (!stemMatches(part.stem, role, voice)) continue;

                rampLevel(part.gain.gain, levelOf({ role, volume }));
                part.volume = volume;
                moved++;
            }

            return moved;
        },

        /// Swaps the short version's pieces mid-song, for a cut switched before it is reached. The
        /// song carries on from the same moment: what is sounding keeps sounding and only what has
        /// not started yet is scheduled again, so nobody hears the change until the seam. Returns
        /// false for a mix that is not playing a short version, which has no pieces to swap.
        retime(next) {
            if (!pieces) return false;

            const taken = Array.isArray(next) && next.length > 0 ? next : null;
            if (!taken) return false;

            const song = toSong(songTime());
            pieces = takePieces(taken);
            const now = ctx.currentTime;
            const at = toShort(song);

            if (startedAt === null) { position = at; return true; }

            // Still in the start lead: nothing has sounded, so the plain way costs nothing. Already
            // inside a cut just switched on (the host greys a cut out only from its own clock): the
            // sound is in the part now left out, so it jumps to the seam as a seek does.
            if (now < startedAt || song < pieces[pieceAt(at)].from) {
                stopSources();
                startSources(at);
                return true;
            }

            // The clock carries on: this instant now reads as the new short time.
            position = at - (now - startedAt);

            const playing = groups.filter((group) => group.begin <= now).at(-1);
            for (const group of groups) if (group !== playing && group.begin > now) releaseGroup(group, now);
            groups = playing ? [playing] : [];

            const index = pieceAt(at);
            const last = index === pieces.length - 1;
            const seamAt = now + (pieces[index].to - song);

            if (playing) {
                for (const { source, gain } of playing.members) {
                    // A later stop replaces an earlier one that has not happened yet.
                    gain.gain.cancelScheduledValues(now);
                    gain.gain.setValueAtTime(1, now);

                    if (last) {
                        source.stop(now + Math.max(0, source.buffer.duration - song) + 1);
                    } else {
                        gain.gain.setValueCurveAtTime(SHORT_CROSSFADE_OUT, seamAt, SHORT_CROSSFADE_SECONDS);
                        source.stop(seamAt + SHORT_CROSSFADE_SECONDS);
                    }
                }
            }

            for (let k = index + 1; k < pieces.length; k++)
                groups.push(startGroup(k, pieces[k].from, now + (shortStarts[k] - at), true));

            return true;
        },

        /// Everything a fresh mixer needs to carry on from here: the stems at their current levels,
        /// those already decoded, the position, and whether the host has it playing — started, not
        /// sounding, since a context a wake left behind may report either.
        snapshot() {
            return {
                stems: parts.map((part) => ({ ...part.stem, volume: part.volume })),
                buffers: parts.map((part) => part.buffer),
                currentTime: songTime() - startOffsetSeconds,
                playing: startedAt !== null,
                pieces: pieces ? pieces.map((piece) => ({ ...piece })) : null,
                songVolume: songPercent,
            };
        },

        /// Lets go of this mix's own nodes, never the context: that is the screen's, and closing it
        /// is the pop this exists to avoid. Resolves once the nodes are off the graph, which is
        /// after the stop edge has run, so a caller closing a retired context cannot cut it short.
        destroy() {
            abandoned.abort();
            stopSources();
            startedAt = null;

            // The buffers are the song held as PCM, and there is one of these per song: dropped
            // here rather than left for the collector to notice.
            for (const part of parts) part.buffer = null;

            return new Promise((resolve) => {
                // A margin past the edge: the timer and the audio clock are not the same clock.
                setTimeout(() => {
                    for (const part of parts) { try { part.gain.disconnect(); } catch { /* already gone */ } }
                    try { edge.disconnect(); } catch { /* already gone */ }
                    try { song.disconnect(); } catch { /* already gone */ }
                    if (limiter) { try { limiter.disconnect(); } catch { /* already gone */ } }
                    try { master.disconnect(); } catch { /* already gone */ }
                    resolve();
                }, EDGE_FADE_SECONDS * 1000 + 50);
            });
        },
    };
}

/// Replaces a mix with one on a fresh context, at the same place and levels, for a machine that
/// slept under it. Resolves null when `stillWanted()` says a load or stop replaced it meanwhile.
/// `create(stems, buffers)` is handed the stems already decoded, so the song is not fetched again.
///
/// The old context is closed before the new one opens: a context opened while another is still
/// open may be handed that one's output, and a wake is what leaves an output dead. This is the one
/// place the screen's context is replaced while still open.
async function rebuildStemMixer(mixer, create, stillWanted) {
    const state = mixer.snapshot();
    const dead = mixer.analysisSource().context;

    // Retired before the wait, so a load landing during it cannot open onto the dead context.
    const owned = retireStemAudioContext(dead);
    await mixer.destroy();
    if (owned) {
        try { await Promise.resolve(dead.close()).catch(() => {}); } catch { /* already closed */ }
    }

    if (!stillWanted()) return null;

    const next = create(state.stems, state.buffers, state.pieces, state.songVolume);
    next.currentTime = state.currentTime;

    return { mixer: next, playing: state.playing, position: state.currentTime };
}
