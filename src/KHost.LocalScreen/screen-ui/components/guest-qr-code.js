// The guest QR code: the code the venue chose for guests to scan, with its caption. Everything about
// it (picture, quiet zone, module count) is resolved on the host, so two screens in a room agree.

registerComponent('guest-qr-code', {
    create(doc) {
        // A figure, so its caption belongs to it.
        const figure = doc.createElement('figure');
        figure.className = 'kh-qr';

        const image = doc.createElement('img');
        // Decorative in the accessibility sense: nobody reads a karaoke screen with a reader, and a
        // code carries its meaning by being one.
        image.alt = '';
        const caption = doc.createElement('figcaption');
        caption.hidden = true;

        figure.appendChild(image);
        figure.appendChild(caption);
        return figure;
    },

    update(figure, content) {
        const [image, caption] = figure.children;
        if (!content || !content.imageUrl) return false;

        // Set only when it moved: the same picture again must not reload.
        if (image.getAttribute('src') !== content.imageUrl) image.setAttribute('src', content.imageUrl);

        // A denser code in the same place has smaller modules; below about three pixels each no
        // phone reads it, so the module count sets a floor the size step cannot go under.
        if (Number.isFinite(content.modules) && content.modules > 0) figure.style.setProperty('--kh-qr-modules', String(content.modules));
        else figure.style.removeProperty('--kh-qr-modules');

        if (Number.isFinite(content.safeZone) && content.safeZone > 0) figure.style.setProperty('--kh-qr-safezone', String(content.safeZone));
        else figure.style.removeProperty('--kh-qr-safezone');

        caption.textContent = content.caption || '';
        caption.hidden = !content.caption;
        return true;
    },
});
