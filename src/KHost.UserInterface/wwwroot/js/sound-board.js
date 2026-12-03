// The sound board's pads: a click or the pad's key plays its clip on this computer, from the start,
// at the pad's own volume (data-volume).
// Played here rather than through Blazor so a pad answers at once; Blazor only draws the pads
// (data-url, data-key) and opens the editor. Keys are matched on position (event.code), as in
// shortcuts.js, and only while the board is open: the listener goes with the dialog.

const PLAYING = 'kh-sound-board__pad--playing';

function isTextEntry(element) {
    if (!(element instanceof HTMLElement)) return false;
    if (window.KHostBrowserKeys) return window.KHostBrowserKeys.isTextEntry(element);
    const tag = element.tagName;
    return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || element.isContentEditable;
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

    function track() {
        let any = false;
        for (const { audio, pad } of clips.values()) {
            if (!pad || audio.paused) continue;
            // Still playing, but a first play may not know its length yet: keep looking.
            any = true;
            if (audio.duration)
                pad.style.setProperty('--kh-pad-progress', String(Math.min(1, audio.currentTime / audio.duration)));
        }
        frame = any ? requestAnimationFrame(track) : 0;
    }

    function play(pad) {
        const url = pad.dataset.url;
        if (!url) return;

        let clip = clips.get(url);
        if (!clip) {
            const audio = new Audio(url);
            audio.preload = 'auto';
            clip = { audio, pad };
            audio.addEventListener('ended', () => {
                clip.pad?.classList.remove(PLAYING);
                clip.pad?.style.setProperty('--kh-pad-progress', '0');
            });
            clips.set(url, clip);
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
        for (const { audio, pad } of clips.values()) {
            audio.pause();
            audio.currentTime = 0;
            pad?.classList.remove(PLAYING);
            pad?.style.setProperty('--kh-pad-progress', '0');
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
