// The console's half of a plugin page dialog (PluginPageDialog): the page in its iframe posts through the page
// kit (page-kit.js) to size, title and close the dialog, and is told when the console's theme changes.
// A post is taken only from this frame's own window, on the console's own origin (the page is served from it),
// in the kit's shape, with values in range; anything else is dropped without a word.
// The .NET methods are named by the caller (nameof), so a rename there can't break this silently.

const FROM_PAGE = 'plugin-page';
const TO_PAGE = 'plugin-page-host';
export const MAX_HEIGHT = 10000;
export const MAX_TITLE_LENGTH = 200;

const frames = new WeakMap();

/// What a message event from the page asks for, or null when it is not one the dialog takes.
export function readPageMessage(event, frameWindow, origin) {
    if (!event || !frameWindow || event.source !== frameWindow) return null;
    if (typeof origin !== 'string' || event.origin !== origin) return null;

    const data = event.data;
    if (!data || typeof data !== 'object' || data.khost !== FROM_PAGE) return null;

    switch (data.type) {
        case 'resize':
            return typeof data.height === 'number' && Number.isFinite(data.height) && data.height > 0
                ? { type: 'resize', height: Math.min(Math.ceil(data.height), MAX_HEIGHT) }
                : null;
        case 'title':
            return typeof data.title === 'string'
                ? { type: 'title', title: data.title.trim().slice(0, MAX_TITLE_LENGTH) }
                : null;
        case 'close':
            return { type: 'close' };
        default:
            return null;
    }
}

export function attach(frame, dotnet, methods) {
    if (!frame || frames.has(frame)) return;

    const onMessage = (event) => {
        const message = readPageMessage(event, frame.contentWindow, window.location.origin);
        if (!message) return;

        switch (message.type) {
            case 'resize': dotnet.invokeMethodAsync(methods.resize, message.height); break;
            case 'title': dotnet.invokeMethodAsync(methods.title, message.title); break;
            case 'close': dotnet.invokeMethodAsync(methods.close); break;
        }
    };

    window.addEventListener('message', onMessage);
    frames.set(frame, onMessage);
}

/// Tells the page the console's theme changed, so page-kit.js reloads its stylesheet. Sent only to the console's
/// own origin: a frame that navigated elsewhere never hears it.
export function notifyTheme(frame) {
    const target = frame?.contentWindow;
    if (!target) return;

    try {
        target.postMessage({ khost: TO_PAGE, type: 'theme' }, window.location.origin);
    } catch {
        // An origin the browser can't name (an opaque one) takes no message.
    }
}

export function detach(frame) {
    const onMessage = frame && frames.get(frame);
    if (!onMessage) return;

    window.removeEventListener('message', onMessage);
    frames.delete(frame);
}
