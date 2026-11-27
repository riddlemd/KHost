// Song & artist: the song being sung. Out of sight while the intro card names it full size, its room
// held so the words keep their size.

registerComponent('song-title', {
    moments: ['singing'],
    hiddenIn: ['intro'],
    placeholder: { title: '\u00a0', artist: '\u00a0' },

    create(doc) { return createScreenChip(doc, 'song', 'Now singing'); },

    update(chip, content) { return setScreenChip(chip, content && content.title, content && content.artist); },
});
