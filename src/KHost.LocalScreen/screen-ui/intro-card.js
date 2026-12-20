// Names the song and its singer from the song's start until its first page of words arrives.
//
// Only for a song whose words this screen draws itself: the host sends a card only beside a
// timing, since a picture that carries its own words carries its own intro. It reads the same
// clock the words do, so a seek past the first page takes it down and a seek back puts it up.
// Its layer is the words' area of the screen layout's grid, so it fits where the words will.

/// Seconds the card takes to go, ending as the first page shows: the page's lines may land where
/// the card was, and words drawn through a card read as neither.
const INTRO_FADE_SECONDS = 0.6;

/// How opaque the card is at song position t, given when the first page shows.
function introCardOpacity(t, firstPageAt) {
    if (t === null || t === undefined || firstPageAt === null) return 0;
    return Math.max(0, Math.min(1, (firstPageAt - t) / INTRO_FADE_SECONDS));
}

/// When the first page of these words shows, or null with none. The card is up until then, and the
/// screen layout's Intro moment ends there too.
function introCardFirstPageAt(timing) {
    const pages = (timing && timing.pages) || [];
    return pages.length === 0 ? null : Math.min(...pages.map((page) => page.showFromSeconds));
}

/// The band of the lyric page the card may use, in the timing's own units: the whole page, or the
/// part above a count-in bar that runs while the card is up, which the room is reading as its cue.
/// `from` is where the words' clock starts, below zero while a lead-in holds the song back.
function introCardBand(lyrics, firstPageAt, from = 0) {
    const bounds = (lyrics && lyrics.bounds) || null;
    const height = (bounds && bounds.height) || DEFAULT_FRAME.height;
    const gap = height * 0.03;
    let top = 0;
    let bottom = height;

    for (const countIn of (lyrics && lyrics.countIns) || []) {
        const box = countIn.position;
        if (!box || countIn.startSeconds >= firstPageAt || countIn.endSeconds <= from) continue;

        bottom = Math.min(bottom, box.y - gap);
    }

    // A bar near the top leaves too little above it to read a title in, so the card goes under it.
    if (bottom - top < height * 0.3) {
        top = 0;
        bottom = height;
        for (const countIn of (lyrics && lyrics.countIns) || []) {
            const box = countIn.position;
            if (!box || countIn.startSeconds >= firstPageAt || countIn.endSeconds <= from) continue;

            top = Math.max(top, box.y + box.height + gap);
        }
    }

    return { top, bottom };
}

/// `clock` answers the song position in seconds, or null when nothing is holding the song.
function createIntroCard(layer, clock) {
    const card = document.createElement('div');
    card.className = 'kh-intro';
    card.hidden = true;
    layer.appendChild(card);

    let lyrics = null;
    let firstPageAt = null;
    let from = 0;
    let frame = 0;

    function line(className, text) {
        const el = document.createElement('span');
        el.className = className;
        el.textContent = text;
        return el;
    }

    /// Fits the card into the band over the page, the page fitted exactly as the words are fitted,
    /// so the card lands above the bar however the screen is shaped.
    function layout() {
        const width = layer.clientWidth || 0;
        const height = layer.clientHeight || 0;
        const bounds = (lyrics && lyrics.bounds) || null;
        const logicalW = (bounds && bounds.width) || DEFAULT_FRAME.width;
        const logicalH = (bounds && bounds.height) || DEFAULT_FRAME.height;
        const scale = Math.min(width / logicalW, height / logicalH);
        const offsetX = (width - logicalW * scale) / 2;
        const offsetY = (height - logicalH * scale) / 2;
        const band = introCardBand(lyrics, firstPageAt, from);
        const bandHeight = (band.bottom - band.top) * scale;

        card.style.left = `${offsetX}px`;
        card.style.width = `${logicalW * scale}px`;
        card.style.top = `${offsetY + band.top * scale}px`;
        card.style.height = `${bandHeight}px`;

        // Sized off whichever is tighter, the page's width or the band's height, so a long title
        // on a short band shrinks rather than running into the bar.
        const unit = Math.min(logicalW * scale / 100, bandHeight / 36);
        card.style.setProperty('--kh-intro-unit', `${Math.max(0, unit)}px`);
    }

    function tick() {
        const opacity = introCardOpacity(firstPageAt === null ? null : clock(), firstPageAt);

        card.hidden = opacity <= 0;
        card.style.opacity = String(opacity);

        if (!card.hidden) layout();
    }

    let frameFailed = false;

    /// Asks for the next frame whatever this one does: a throw that left a stale frame id behind
    /// kept every later set() from starting the loop, and later cards stayed up over their words.
    function loop() {
        try {
            tick();
        } catch (e) {
            if (!frameFailed) console.error(`intro card frame: ${(e && e.stack) || e}`);
            frameFailed = true;
        }
        frame = firstPageAt === null ? 0 : requestAnimationFrame(loop);
    }

    return {
        /// `intro` is the host's card and `timing` the words it heads; either null clears the card.
        /// `leadInSeconds` is how long a hold runs the clock below zero ahead of the song.
        set(intro, timing, leadInSeconds = 0) {
            const pages = (timing && timing.pages) || [];
            card.replaceChildren();
            from = leadInSeconds > 0 ? -leadInSeconds : 0;

            if (!intro || !intro.title || pages.length === 0) {
                lyrics = null;
                firstPageAt = null;
                tick();
                return;
            }

            lyrics = timing;
            firstPageAt = introCardFirstPageAt(timing);

            // Nodes, not markup: a singer types their own name.
            card.appendChild(line('kh-intro__title', intro.title));
            if (intro.artist) card.appendChild(line('kh-intro__artist', intro.artist));
            if (intro.singer) {
                const singer = line('kh-intro__singer', '');
                singer.appendChild(line('kh-intro__label', 'Sung by'));
                singer.appendChild(document.createTextNode(` ${intro.singer}`));
                card.appendChild(singer);
            }

            tick();
            if (!frame) frame = requestAnimationFrame(loop);
        },
    };
}
