// The break music card: what the break music is playing. The host sends it only while the music
// plays with a title, so there is nothing to work out here.

registerComponent('break-music-card', {
    moments: ['between'],

    create(doc) {
        const card = doc.createElement('div');
        card.className = 'kh-break-music';

        // The title carries the weight; the artist is the quieter half of the same thought. Text
        // off a provider, which is exactly why it is built as nodes rather than markup.
        const title = doc.createElement('span');
        title.className = 'kh-break-music__title';
        const artist = doc.createElement('span');
        artist.className = 'kh-break-music__artist';
        artist.hidden = true;

        card.appendChild(title);
        card.appendChild(artist);
        return card;
    },

    update(card, content) {
        const [title, artist] = card.children;
        title.textContent = (content && content.title) || '';
        artist.textContent = (content && content.artist) || '';
        artist.hidden = !(content && content.artist);
        return !!(content && content.title);
    },
});
