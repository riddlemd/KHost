// The host logo: the host's (the KJ company's) logo picture, small, drawn as the venue logo is
// (createScreenLogo and updateScreenLogo, in venue-logo.js, which loads first).

registerComponent('host-logo', {
    create(doc, ctx) { return createScreenLogo(doc, ctx); },
    update: updateScreenLogo,
});
