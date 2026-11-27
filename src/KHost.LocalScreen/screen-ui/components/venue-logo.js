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

        if (image.getAttribute('src') !== url) {
            image.hidden = false;
            image.setAttribute('src', url);
        }
        return true;
    },
});
