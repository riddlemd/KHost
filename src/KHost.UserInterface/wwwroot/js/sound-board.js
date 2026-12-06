// The sound board's pads: a click or the pad's key plays its clip on this computer, from the start,
// at the pad's own volume (data-volume).
// Played here rather than through Blazor so a pad answers at once; Blazor only draws the pads
// (data-url, data-key) and opens the editor. Keys are matched on position (event.code), as in
// shortcuts.js, and only while the board is open: the listener goes with the dialog.

const PLAYING = 'kh-sound-board__pad--playing';

// The one "is the host typing?" rule, from browser-keys.js: a classic script both host pages load long
// before this module is imported, so it is always there (ConsoleScriptOrderTests).
function isTextEntry(element) {
    return element instanceof HTMLElement && window.KHostBrowserKeys.isTextEntry(element);
}

function volumeOf(value) {
    const level = Number.parseFloat(value);
    return Number.isFinite(level) ? Math.min(1, Math.max(0, level)) : 0.8;
}

export function init(root) {
    const clips = new Map();
    let trial = null;
    let frame = 0;

    function editing() {
        return root.dataset.editing === 'true';
    }

    /// The pad element showing this clip now. Pads move (dragged to another slot) and Blazor reuses a
    /// slot's element for whichever pad sits there, so the element a clip started on may since have
    /// become another pad: the clip is found again by its part (board or song row) and URL on every
    /// frame. The part matters because a board pad copied into the song's row plays the same file.
    function padFor(part, url, fallback) {
        const pad = root.querySelector('[data-part="' + CSS.escape(part) + '"][data-url="' + CSS.escape(url) + '"]');
        return pad || (fallback && fallback.dataset.url === url && fallback.dataset.part === part ? fallback : null);
    }

    function clipKey(pad) {
        return (pad.dataset.part || 'board') + '\n' + pad.dataset.url;
    }

    function letGo(pad) {
        pad?.classList.remove(PLAYING);
        pad?.style.setProperty('--kh-pad-progress', '0');
    }

    function track() {
        let any = false;
        for (const clip of clips.values()) {
            if (clip.audio.paused) continue;

            const pad = padFor(clip.part, clip.url, clip.pad);
            if (pad !== clip.pad) {
                // Moved: the old element now shows another pad, which isn't playing.
                if (clip.pad && clip.pad.dataset.url !== clip.url) letGo(clip.pad);
                clip.pad = pad;
            }
            if (!pad) continue;

            // Still playing, but a first play may not know its length yet: keep looking.
            any = true;
            // Put back after a redraw that rewrote the class list.
            pad.classList.add(PLAYING);
            if (clip.audio.duration)
                pad.style.setProperty('--kh-pad-progress', String(Math.min(1, clip.audio.currentTime / clip.audio.duration)));
        }
        frame = any ? requestAnimationFrame(track) : 0;
    }

    function play(pad) {
        const url = pad.dataset.url;
        if (!url) return;

        const key = clipKey(pad);
        let clip = clips.get(key);
        if (!clip) {
            const audio = new Audio(url);
            audio.preload = 'auto';
            clip = { audio, pad, url, part: pad.dataset.part || 'board' };
            audio.addEventListener('ended', () => letGo(padFor(clip.part, url, clip.pad)));
            clips.set(key, clip);
        }

        // A pad redrawn by Blazor is a new element; follow it.
        clip.pad = pad;
        clip.audio.volume = volumeOf(pad.dataset.volume);
        // Pressed again while it plays: from the start, not a second copy and not a stop.
        clip.audio.currentTime = 0;
        clip.audio.play().catch(() => pad.classList.remove(PLAYING));
        pad.classList.add(PLAYING);
        pad.style.setProperty('--kh-pad-progress', '0');
        if (!frame) frame = requestAnimationFrame(track);
    }

    function onClick(event) {
        if (editing() || !(event.target instanceof Element) || event.target.closest('[data-edit]')) return;
        const pad = event.target.closest('[data-url]');
        if (pad && root.contains(pad)) play(pad);
    }

    function onKeyDown(event) {
        if (event.ctrlKey || event.metaKey || event.altKey || event.repeat) return;
        if (editing() || isTextEntry(event.target)) return;

        const pad = root.querySelector('[data-url][data-key="' + event.code + '"]');
        if (!pad) return;

        event.preventDefault();
        play(pad);
    }

    root.addEventListener('click', onClick);
    document.addEventListener('keydown', onKeyDown);

    function stopAll() {
        if (trial) trial.pause();
        for (const { audio, pad, url, part } of clips.values()) {
            audio.pause();
            audio.currentTime = 0;
            letGo(padFor(part, url, pad));
        }
    }

    return {
        // The editor's ▶: the sound being edited, at the volume being set, from the start.
        preview(url, volume) {
            if (!trial || trial.dataset.url !== url) {
                if (trial) trial.pause();
                trial = new Audio(url);
                trial.dataset.url = url;
            }
            trial.volume = volumeOf(volume);
            trial.currentTime = 0;
            trial.play().catch(() => {});
        },
        stopAll,
        dispose() {
            root.removeEventListener('click', onClick);
            document.removeEventListener('keydown', onKeyDown);
            if (frame) cancelAnimationFrame(frame);
            stopAll();
            for (const { audio } of clips.values()) audio.removeAttribute('src');
            if (trial) trial.removeAttribute('src');
            trial = null;
            clips.clear();
        },
    };
}
