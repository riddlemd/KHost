// Drives the venue dialog's screen preview: the screen's own page in an iframe, spoken to through
// the preview protocol ({khostPreview: ...} posts both ways).
// The frame may load after .NET has started posting, or load again (a reload, the section folding),
// so the latest of everything is kept and sent again on every load; the page treats each message as
// whole state, so getting one twice is harmless.
// The .NET method is named by the caller (nameof), so a rename there can't break this silently.

const frames = new WeakMap();

// What the page posts back: a drag dropped, a component clicked, the words measured.
const RELAYED = new Set(['moved', 'picked', 'metrics']);

export function attach(frame, dotnet, method) {
    if (!frame || frames.has(frame)) return;

    const state = {
        // Page messages by type and component key, in first-seen order, so a replay keeps the order.
        messages: new Map(),
        moment: null,
        editable: null,
        backdrop: null,
    };

    const send = (data) => frame.contentWindow?.postMessage(data, '*');

    const replay = () => {
        if (state.messages.size) send({ khostPreview: 'messages', messages: [...state.messages.values()] });
        if (state.editable) send(state.editable);
        if (state.moment) send(state.moment);
        if (state.backdrop) send(state.backdrop);
    };

    const onMessage = (event) => {
        // The frame has no origin of its own (sandboxed), so its window is how it is told apart.
        if (event.source !== frame.contentWindow) return;

        const data = event.data;
        if (!data || !RELAYED.has(data.khostPreview)) return;

        dotnet.invokeMethodAsync(method, {
            khostPreview: data.khostPreview,
            key: data.key ?? null,
            row: data.row ?? null,
            index: Number.isInteger(data.index) ? data.index : null,
            gapIndex: Number.isInteger(data.gapIndex) ? data.gapIndex : null,
            wordsHeight: typeof data.wordsHeight === 'number' ? data.wordsHeight : null,
            topOverflow: typeof data.topOverflow === 'boolean' ? data.topOverflow : null,
            bottomOverflow: typeof data.bottomOverflow === 'boolean' ? data.bottomOverflow : null,
        });
    };

    window.addEventListener('message', onMessage);
    frame.addEventListener('load', replay);

    // The frame is a full-size screen shrunk to its box: keep the shrink matched to the box's width.
    const box = frame.parentElement;
    const fit = () => { if (box?.clientWidth) frame.style.setProperty('--kh-preview-scale', String(box.clientWidth / 1920)); };
    const resize = typeof ResizeObserver === 'function' && box ? new ResizeObserver(fit) : null;
    resize?.observe(box);
    fit();

    frames.set(frame, { state, send, onMessage, replay, resize });
}

export function post(frame, message) {
    const entry = frames.get(frame);
    if (!entry || !message) return;

    const { state, send } = entry;
    switch (message.khostPreview) {
        case 'messages':
            for (const m of message.messages ?? []) state.messages.set(`${m.type}:${m.key ?? ''}`, m);
            break;
        case 'moment':
            state.moment = message;
            break;
        case 'editable':
            state.editable = message;
            break;
        case 'backdrop':
            state.backdrop = message;
            break;
    }

    send(message);
}

export function detach(frame) {
    const entry = frames.get(frame);
    if (!entry) return;

    window.removeEventListener('message', entry.onMessage);
    frame.removeEventListener('load', entry.replay);
    entry.resize?.disconnect();
    frames.delete(frame);
}
