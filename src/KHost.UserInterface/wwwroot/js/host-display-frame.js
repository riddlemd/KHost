// Tells the host display (the screen page in Now Playing's square, host-display.js) whether the console
// can see it, so it draws and decodes nothing while it can't: the console window hidden or minimized,
// or the square out of the console's view. The page also watches for itself (its document shares the
// window's visibility, and it has its own IntersectionObserver); this is the console's word on top.
// Posts {khostHostDisplay: 'view', visible} to the frame's own origin only.

const frames = new WeakMap();

export function attach(frame) {
    if (!frame || frames.has(frame)) return;

    let onScreen = true;
    const origin = (() => {
        try { return new URL(frame.src, window.location.href).origin; } catch { return null; }
    })();

    const visible = () => document.visibilityState !== 'hidden' && onScreen;

    const post = () => {
        if (!origin || origin === 'null') return;
        frame.contentWindow?.postMessage({ khostHostDisplay: 'view', visible: visible() }, origin);
    };

    const observer = typeof IntersectionObserver === 'function'
        ? new IntersectionObserver((entries) => {
            const latest = entries[entries.length - 1];
            if (!latest) return;
            onScreen = latest.isIntersecting === true;
            post();
        }, { threshold: 0 })
        : null;
    observer?.observe(frame);

    document.addEventListener('visibilitychange', post);
    // A page that loads (or loads again) starts out trusting nothing it was told before.
    frame.addEventListener('load', post);

    frames.set(frame, { observer, post });
}

export function detach(frame) {
    const state = frame && frames.get(frame);
    if (!state) return;

    state.observer?.disconnect();
    document.removeEventListener('visibilitychange', state.post);
    frame.removeEventListener('load', state.post);
    frames.delete(frame);
}
