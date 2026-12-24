// The marquee: a band scrolling who is up next and the venue's own line. A band, so it stretches
// across whatever its row leaves and stacks with the lyric bar when they share a row; its text size
// is its own setting, not the layout's size step.

// Pixels per second the band travels when a venue has not chosen. A rate, not a lap time, so a
// long line does not race to keep the same pace as a short one.
const MARQUEE_SPEED = 90;
const MARQUEE_SPEED_MIN = 15;
const MARQUEE_SPEED_MAX = 400;

// A ceiling on the tiling. A one-word band on a wide screen would otherwise ask for dozens of
// copies, and past a point the band is full either way. What it buys is nodes, not smoothness.
const MARQUEE_COPIES_MAX = 12;

// The band sits on an edge of the picture: a size past the ceiling covers the picture rather than
// sitting on it.
const MARQUEE_FONT_SIZE_MIN_PX = 12;
const MARQUEE_FONT_SIZE_MAX_PX = 96;

// How long a lap takes at the venue's speed. No floor: a short line held to a minimum lap time
// crawled below the chosen speed (a 270px line held to 4s moved at 67px a second when 200 was
// chosen), so the band's pace depended on how long the line was. A copy with no width yet has
// nothing to cross and takes a nominal second.
function marqueeLapSeconds(distance, speed) {
    return distance > 0 ? distance / speed : 1;
}

// A drag reports every frame, and re-tiling replaces the track's children, which restarts the scroll.
const MARQUEE_RETILE_SETTLE_MS = 150;

// Kind -> the class that colors it; 'other' and 'separator' are handled separately below.
const MARQUEE_SEGMENT_CLASSES = { singer: 'marquee-singer', song: 'marquee-song' };

/// Each band's parts and what it last drew, kept off the element so nothing else can reach them.
const marqueeParts = new WeakMap();

function marqueeChip(doc, text, className) {
    const el = doc.createElement('span');
    el.className = className;
    el.textContent = text;
    return el;
}

/// Re-tiles the track so one copy's width is never less than the band it has to cross, and times a
/// lap at the venue's speed; restarts the scroll only when either moved. One copy is window-wide,
/// a fraction of one on a television, so this is asked again whenever the band changes width.
function measureMarquee(parts) {
    const { band, track, viewport } = parts;
    const first = track.firstElementChild;
    if (!first || band.hidden) return;

    const width = (viewport && viewport.clientWidth) || band.clientWidth;
    if (parts.once) {
        measureMarqueeOnce(parts, width);
        return;
    }
    band.dataset.repeat = 'fill';
    band.style.removeProperty('--marquee-enter');
    parts.passEnter = undefined;

    const copyWidth = first.getBoundingClientRect().width;

    // A copy with no width yet, or a band with none, is nothing to divide by. Two is right as soon
    // as one copy is wider than the band anyway.
    let copies = 2;
    if (copyWidth > 0 && width > 0) copies = Math.min(MARQUEE_COPIES_MAX, Math.ceil(width / copyWidth) + 1);

    if (copies !== track.childElementCount) {
        const template = first.cloneNode(true);
        const all = [];
        for (let i = 0; i < copies; i++) all.push(template.cloneNode(true));
        track.replaceChildren(...all);
    }
    band.style.setProperty('--marquee-copies', String(copies));

    // One copy's width: the distance a lap actually travels, which is what the venue's speed is in
    // pixels a second of.
    const distance = track.scrollWidth / copies;
    const seconds = marqueeLapSeconds(distance, parts.speed);
    const duration = `${seconds}s`;
    const durationChanged = duration !== band.style.getPropertyValue('--marquee-duration');
    band.style.setProperty('--marquee-duration', duration);

    // New words or a new pace re-time the lap. The animation lives in the stylesheet; clearing it
    // and forcing a reflow restarts its clock, and a negative delay starts the new lap as many
    // pixels along as the old one had got, so a count ticking over or a singer joining doesn't
    // send the band back to its start.
    if (parts.restart || durationChanged) {
        const along = marqueePixelsAlong(parts);
        parts.restart = false;
        track.style.animation = 'none';
        void track.offsetWidth;
        track.style.animation = '';
        const lead = distance > 0 ? ((along % distance) / distance) * seconds : 0;
        track.style.animationDelay = lead > 0 ? `-${Number(lead.toFixed(3))}s` : '0s';
    }
    parts.distance = distance;
}

/// Once per pass: one copy enters at the band's far edge and crosses all of it before the next
/// pass, so a short line is not tiled across the band. A pass is the band's width plus the copy's.
/// The band first shows with the text at its near edge, as the tiled band does; new words or a new
/// pace keep the text where it stands on the screen rather than sending it back.
function measureMarqueeOnce(parts, width) {
    const { band, track } = parts;

    band.dataset.repeat = 'once';
    band.style.setProperty('--marquee-copies', '1');

    const enter = Math.max(0, width);
    const distance = enter + track.scrollWidth;
    const seconds = marqueeLapSeconds(distance, parts.speed);
    const duration = `${seconds}s`;
    const durationChanged = duration !== band.style.getPropertyValue('--marquee-duration');
    const enterChanged = `${enter}px` !== band.style.getPropertyValue('--marquee-enter');
    band.style.setProperty('--marquee-duration', duration);
    band.style.setProperty('--marquee-enter', `${enter}px`);

    if (parts.restart || durationChanged || enterChanged) {
        // Where the text's start stands on the band now: the far edge at the start of a pass, zero
        // at the near edge. A band just shown, or one coming from the tiled mode, starts at zero.
        const running = parts.passEnter !== undefined && marqueeIsRunning(parts);
        const standsAt = running ? parts.passEnter - marqueePixelsAlong(parts) : 0;
        parts.restart = false;
        track.style.animation = 'none';
        void track.offsetWidth;
        track.style.animation = '';
        const along = Math.min(Math.max(enter - standsAt, 0), distance);
        const lead = distance > 0 ? (along / distance) * seconds : 0;
        track.style.animationDelay = lead > 0 ? `-${Number(lead.toFixed(3))}s` : '0s';
    }
    parts.distance = distance;
    parts.passEnter = enter;
}

function marqueeIsRunning(parts) {
    return typeof parts.track.getAnimations === 'function' && parts.track.getAnimations().length > 0;
}

/// How many pixels into its current lap the band's scroll is: zero when nothing is running (a band
/// just shown, or reduced motion holding it still).
function marqueePixelsAlong(parts) {
    const running = typeof parts.track.getAnimations === 'function' ? parts.track.getAnimations()[0] : null;
    const progress = running?.effect?.getComputedTiming?.().progress;
    return Number.isFinite(progress) && parts.distance > 0 ? progress * parts.distance : 0;
}

registerComponent('marquee', {
    band: true,
    sized: false,

    // Held through a song whose queue runs dry, so the words do not grow under the last singer.
    placeholder: { message: '\u00a0' },

    create(doc, ctx = {}) {
        const band = doc.createElement('div');
        band.className = 'kh-marquee';
        band.hidden = true;

        const pin = marqueeChip(doc, 'Up next', 'kh-marquee__pin');
        const viewport = doc.createElement('div');
        viewport.className = 'kh-marquee__viewport';
        const track = doc.createElement('div');
        track.className = 'kh-marquee__track';
        viewport.appendChild(track);
        band.appendChild(pin);
        band.appendChild(viewport);

        const parts = { doc, band, track, viewport, signature: null, speed: MARQUEE_SPEED, restart: false, once: false };
        marqueeParts.set(band, parts);

        // The band's width is not fixed: a resized window or a badge placed beside it leaves the
        // copies that covered it a moment ago covering only a fraction. Debounced: once the drag
        // settles is the only time worth restarting the scroll.
        const ResizeObserverType = ctx.ResizeObserverType;
        if (ResizeObserverType) {
            const setTimer = ctx.setTimer || setTimeout;
            const clearTimer = ctx.clearTimer || clearTimeout;
            let pending = 0;
            new ResizeObserverType(() => {
                clearTimer(pending);
                pending = setTimer(() => measureMarquee(parts), MARQUEE_RETILE_SETTLE_MS);
            }).observe(viewport);
        }

        return band;
    },

    update(band, content) {
        const parts = marqueeParts.get(band);
        const entries = content && Array.isArray(content.entries) ? content.entries : [];
        const hasEntries = entries.length > 0;

        // Nothing to say is not a band across the screen. A venue can leave the message empty and
        // run zero singers, and the room should just see the video.
        if (!content || (!hasEntries && !content.message)) {
            band.hidden = true;
            parts.signature = null;
            return false;
        }

        const doc = parts.doc;
        const glyph = content.dividerGlyph || '';

        // Pinned only means anything while there are names to label; a message-only band pins nothing.
        const pinned = content.pinLabel === true && hasEntries;

        // Built as nodes, not markup: a venue types the message and a singer types their own name,
        // and neither may reach innerHTML.
        const build = () => {
            const span = doc.createElement('span');

            if (hasEntries) {
                // Held at the edge instead when pinned, so it must not also scroll past.
                if (!pinned) span.appendChild(marqueeChip(doc, 'Up next', 'marquee-label'));

                for (const segment of entries) {
                    if (segment.kind === 'separator') {
                        if (glyph) span.appendChild(marqueeChip(doc, glyph, 'marquee-sep'));
                        continue;
                    }

                    const className = MARQUEE_SEGMENT_CLASSES[segment.kind];
                    span.appendChild(className ? marqueeChip(doc, segment.text, className) : doc.createTextNode(segment.text));
                }
            }

            if (content.message) {
                if (hasEntries && glyph) span.appendChild(marqueeChip(doc, glyph, 'marquee-sep'));
                span.appendChild(marqueeChip(doc, content.message, 'marquee-message'));
            }

            return span;
        };

        // Rebuilt only when what it reads actually changed: swapping in identical nodes still restarts
        // the scroll, which showed as the band jumping back every few seconds. The glyph is in here
        // too: a shape-only edit leaves entries untouched but draws a different character.
        // Once per pass is one copy crossing the whole band; the tiled band starts from two and
        // measures how many more it takes to cover it.
        const once = content.oncePerPass === true;
        const signature = JSON.stringify([entries, pinned, content.message || '', glyph, once]);
        if (signature !== parts.signature) {
            parts.signature = signature;
            if (once !== parts.once) parts.passEnter = undefined;
            parts.once = once;
            parts.track.replaceChildren(...(once ? [build()] : [build(), build()]));
            parts.restart = true;
        }

        band.dataset.pinned = pinned ? 'true' : 'false';
        band.style.setProperty('--marquee-bg', content.backgroundColor || '#000000');
        band.style.setProperty('--marquee-fg', content.textColor || '#f2f2f5');

        // Unset takes the CSS default (today's look); each is independent of the others.
        const optional = (name, value) => (value ? band.style.setProperty(name, value) : band.style.removeProperty(name));
        optional('--marquee-singer-fg', content.singerColor);
        optional('--marquee-song-fg', content.songColor);

        // A chosen divider color draws at full strength; the default currentColor is what carries the
        // dimming instead (see the stylesheet), so an explicit color is not washed out by it too.
        optional('--marquee-sep-fg', content.dividerColor);
        optional('--marquee-sep-opacity', content.dividerColor ? '1' : null);

        // Null means never chosen, not zero: zero is a real, fully-transparent choice.
        const opacity = content.backgroundOpacityPercent;
        optional('--marquee-bg-opacity', typeof opacity === 'number' && Number.isFinite(opacity)
            ? String(Math.min(100, Math.max(0, opacity)) / 100)
            : null);

        // Zero means the venue never chose one, so the stylesheet's own size stands.
        const size = Number(content.fontSizePixels) || 0;
        optional('--marquee-font-size', size > 0
            ? `${Math.min(MARQUEE_FONT_SIZE_MAX_PX, Math.max(MARQUEE_FONT_SIZE_MIN_PX, size))}px`
            : null);

        // Clamped: a speed of zero never finishes a lap, and one past the cap is unreadable.
        const chosen = Number(content.scrollSpeed) || 0;
        parts.speed = chosen > 0 ? Math.min(MARQUEE_SPEED_MAX, Math.max(MARQUEE_SPEED_MIN, chosen)) : MARQUEE_SPEED;

        band.hidden = false;
        // Measured after unhiding, or the track has no width to measure.
        measureMarquee(parts);
        return true;
    },

    /// A band changes width when it moves row or a badge joins it.
    placed(band, placement) {
        if (placement.state !== 'off') measureMarquee(marqueeParts.get(band));
    },
});
