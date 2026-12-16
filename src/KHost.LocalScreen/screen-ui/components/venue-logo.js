// The venue logo: the venue's branding image, small, its height the layout's size step.

registerComponent('venue-logo', {
    create(doc, ctx = {}) {
        const image = doc.createElement('img');
        image.className = 'kh-logo';
        // Decorative, like the code: nobody reads a karaoke screen with a reader.
        image.alt = '';

        // One that will not load is nothing to show, not a broken-image box in a row: it hides, and
        // the layout gives its room back.
        image.addEventListener('error', () => {
            image.hidden = true;
            if (ctx.refresh) ctx.refresh();
        });
        return image;
    },

    update(image, content) {
        const url = (content && content.imageUrl) || null;
        if (!url) return false;

        // The host's URL is fixed per picture, so a load that failed once (a share not mounted yet)
        // is tried again whenever the host sends it again, rather than hidden for the night.
        if (image.getAttribute('src') !== url || image.hidden) {
            image.hidden = false;
            // Set even when unchanged: setting src always starts a new load.
            image.setAttribute('src', url);
        }
        return true;
    },
});
