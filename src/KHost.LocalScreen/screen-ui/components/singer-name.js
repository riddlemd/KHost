// The singer's name: who is on the mic, as the room should see them (the host resolves the alias).

registerComponent('singer-name', {
    moments: ['singing'],
    placeholder: { name: '\u00a0' },

    create(doc) { return createScreenChip(doc, 'singer', 'On the mic'); },

    update(chip, content) { return setScreenChip(chip, content && content.name); },
});
