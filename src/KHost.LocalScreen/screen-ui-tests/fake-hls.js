'use strict';

// A stand-in for hls.js: records what the page asks of each instance, and lets a test say when the
// manifest is in or an error arrives. Destroyed instances hear nothing, as real ones do.

/// `manifestOnAttach` parses the manifest the moment the element is attached, for tests that only
/// care what happens once the stream is up.
function createFakeHls({ manifestOnAttach = false } = {}) {
    const instances = [];

    class FakeHls {
        static isSupported() { return true; }

        constructor(config) {
            this.config = config;
            this.handlers = new Map();
            this.url = null;
            this.media = null;
            this.destroyed = false;
            instances.push(this);
        }

        on(event, fn) {
            if (!this.handlers.has(event)) this.handlers.set(event, []);
            this.handlers.get(event).push(fn);
        }

        emit(event, data = {}) {
            if (this.destroyed) return;
            for (const fn of this.handlers.get(event) || []) fn(event, data);
        }

        loadSource(url) { this.url = url; }

        attachMedia(media) {
            this.media = media;
            if (manifestOnAttach) this.emit(FakeHls.Events.MANIFEST_PARSED);
        }

        destroy() {
            this.destroyed = true;
            this.media = null;
            this.handlers.clear();
        }
    }

    FakeHls.Events = { MANIFEST_PARSED: 'hlsManifestParsed', ERROR: 'hlsError' };
    FakeHls.ErrorTypes = { NETWORK_ERROR: 'networkError', MEDIA_ERROR: 'mediaError' };

    return { Hls: FakeHls, instances };
}

module.exports = { createFakeHls };
