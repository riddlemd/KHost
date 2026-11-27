// Up next: the next singer and their song. Out of sight while the next-singer card names them full
// size.

registerComponent('up-next', {
    moments: ['between', 'singing'],
    hiddenIn: ['next-singer-card'],

    // The queue can run dry mid-song; the chip's room stays so the words do not grow under it.
    placeholder: { singer: '\u00a0', song: '\u00a0' },

    create(doc) { return createScreenChip(doc, 'next', 'Up next'); },

    update(chip, content) { return setScreenChip(chip, content && content.singer, content && content.song); },
});
