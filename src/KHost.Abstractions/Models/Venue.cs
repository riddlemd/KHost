using KHost.Abstractions.Models.QueueRotation;

namespace KHost.Abstractions.Models;

/// <summary>One room the host runs a show in, with its own settings.</summary>
public class Venue : RepositoryModel
{
    /// <summary>Whether this venue is offered for selection. A disabled venue's data is kept, not
    /// deleted.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The venue's name, shown throughout the host.</summary>
    public required string Name { get; set; }

    /// <summary>A search-friendly form of <see cref="Name"/>, computed by the host — do not set
    /// this directly.</summary>
    public string NameFolded { get; set; } = string.Empty;

    /// <summary>Free-form notes about the venue.</summary>
    public string Notes { get; set; } = "";

    /// <summary>The venue's street address.</summary>
    public string Address { get; set; } = "";

    /// <summary>The venue's phone number.</summary>
    public string Phone { get; set; } = "";

    /// <summary>This venue's own settings.</summary>
    public VenueSettings Settings { get; set; } = new();

    /// <summary>Copies this venue under a fresh id and a new name, as an independent venue with its
    /// own settings.</summary>
    public Venue CloneAs(string name)
    {
        var clone = (Venue)MemberwiseClone();

        clone.Id = Guid.NewGuid();
        clone.Name = name;
        clone.Settings = Settings.Clone();

        return clone;
    }

    /// <summary>A venue's own settings: the show's rules, the screen's look, and how guests reach
    /// it.</summary>
    public class VenueSettings
    {
        /// <summary>Whether a singer's estimated wait is shown on the queue.</summary>
        public bool ShowEstimatedWaitTime { get; set; } = true;

        /// <summary>Whether tipping is offered at this venue at all.</summary>
        public bool TippingEnabled { get; set; } = true;

        /// <summary>The local time of day one show night ends and the next begins at this venue: tips,
        /// songs sung tonight and the first-time boost count from it. Null is 4:00 am, so a show
        /// running past midnight stays one night.</summary>
        public TimeOnly? NightEndsAt { get; set; }

        /// <summary>How far the words are moved against the music at this venue, in milliseconds;
        /// positive shows them later. For a room whose screen runs ahead of or behind its sound, as
        /// some wireless displays do.</summary>
        /// <remarks>Honored up to two seconds either way. A change reaches the song already up.</remarks>
        public int LyricsOffsetMilliseconds { get; set; }

        /// <summary>How long a stop fades the song out at this venue, in seconds: the Stop button,
        /// the stop after the last lyric, and the singer break crossfade's length. Zero stops at
        /// once. Null is five seconds.</summary>
        /// <remarks>Nullable because EF reads a key missing from a stored row as the type's default,
        /// ignoring an initializer. A change reaches the song already up.</remarks>
        public double? StopFadeSeconds { get; set; }

        /// <summary>Where the backing voices start on a multi-track song nobody has mixed at this
        /// venue, 0–100 percent. Null is full.</summary>
        /// <remarks>Nullable for the same reason as <see cref="StopFadeSeconds"/>. Read as each song
        /// loads; a level the turn was sung at wins.</remarks>
        public int? DefaultBackingVolume { get; set; }

        /// <summary>How long a song plays on past its last sung word at this venue before it is
        /// stopped with the stop fade, in seconds; up to ten. Null (or zero) lets every outro run out.</summary>
        /// <remarks>Songs with no timed words are never cut short. A change reaches the song already up.</remarks>
        public int? OutroStopSeconds { get; set; }

        /// <summary>The seconds the dashboard's "Stop after the last lyric" toggle turns back on: the
        /// last ones used here, never Off. Null is five.</summary>
        public int? OutroStopLastSeconds { get; set; }

        /// <summary>How long break music takes to fade down (a singer taking the room, a pause) and back
        /// up (a start or resume) at this venue, in seconds. Zero cuts at once. Null is one and a half.</summary>
        /// <remarks>Every provider is handed it (<see cref="Services.IBreakMusicSettings.FadeDuration"/>),
        /// so no plugin keeps a fade of its own. A change reaches the next fade.</remarks>
        public double? BreakMusicFadeSeconds { get; set; }

        /// <summary>Moves apart timed-lyric colors a color-blind viewer would confuse (duet singers,
        /// sung and unsung words) at this venue. Off when unset.</summary>
        /// <remarks>A change reaches the song already up.</remarks>
        public bool ColorBlindFriendlyLyrics { get; set; }

        /// <summary>Replaces the words in <see cref="LyricWordReplacements"/> in timed lyrics at this
        /// venue, on the screen and in burned-in words alike. Off when unset.</summary>
        /// <remarks>A change reaches the song already up.</remarks>
        public bool LyricWordFilterEnabled { get; set; }

        /// <summary>The words this venue replaces while <see cref="LyricWordFilterEnabled"/> is on. Null
        /// for a venue that has never saved its own list: it uses the host's built-in list of slurs, so
        /// a later version's additions reach it too.</summary>
        public LyricWordReplacements? LyricWordReplacements { get; set; }

        /// <summary>The least run-up, in seconds, a song whose words the screen draws is given before its
        /// first words at this venue: a short intro is topped up to it, one already this long is left as
        /// it is. Zero, the default, gives none.</summary>
        /// <remarks>The console offers Off, 5 and 10; up to ten is honored. Read as each song's words are
        /// sent, so a change applies from the next song.</remarks>
        public int LeadInGraceSeconds { get; set; }

        /// <summary>Whether the host adds a lead-in at this venue to a line the timed lyrics left without
        /// one: a page's first line and a line after a long pause. Off when unset.</summary>
        /// <remarks>A change reaches the song already up.</remarks>
        public bool DynamicLeadIns { get; set; }

        /// <summary>How long the singing has to stop, in seconds, before the next line gets a host-added
        /// lead-in at this venue. Null is three.</summary>
        /// <remarks>Nullable for the same reason as <see cref="StopFadeSeconds"/>. The console offers one
        /// to five. Only read while <see cref="DynamicLeadIns"/> is on.</remarks>
        public int? DynamicLeadInPauseSeconds { get; set; }

        /// <summary>Whether the console's Now Playing header shows this venue's lyrics offset with buttons
        /// to tune it during a song. Off when unset.</summary>
        /// <remarks>Presentation only: only the host sees it.</remarks>
        public bool ShowLyricsOffsetControl { get; set; }

        /// <summary>Which shape the console's key, tempo and vocal controls take at this venue (Now
        /// Playing and Edit Performance). Sliders when unset.</summary>
        /// <remarks>Presentation only. A number naming no style is kept, and draws sliders.</remarks>
        public SongControlStyle SongControlStyle { get; set; }

        /// <summary>Whether the console shows the Preview panel under the singer queue: what the room's
        /// screen shows, drawn a second time for the host. On when unset.</summary>
        /// <remarks>Presentation only. Off skips that second drawing entirely.</remarks>
        public bool ShowPreviewPanel { get; set; } = true;

        /// <summary>How exactly the Singer Queue states each singer's estimated wait at this venue.
        /// Off (to the second) when unset.</summary>
        /// <remarks>Presentation only: the estimate is unchanged, rounding is always up, and the row's
        /// hover text keeps the exact figure.</remarks>
        public EstimatedWaitRounding EstimatedWaitRounding { get; set; }

        /// <summary>Seconds added to a singer's estimated wait at this venue for each singer ahead with
        /// a song queued: the changeover (calling the name, the walk up, the song loading) that song
        /// lengths alone leave out. Zero (Off) when unset.</summary>
        /// <remarks>The console offers Off and half a minute to five, and counts any other number as the
        /// nearest of those. Applied before <see cref="EstimatedWaitRounding"/>.</remarks>
        public int EstimatedWaitGapSeconds { get; set; }

        /// <summary>Which mode the console's Song Search starts in at this venue: a loaded provider's
        /// <c>SourceName</c>, or <c>"Remember"</c> for whatever mode was last picked on the machine. Null
        /// is the local library.</summary>
        /// <remarks>Applies when Song Search next opens. A provider no longer loaded falls back to the
        /// local library.</remarks>
        public string? DefaultSearchMode { get; set; }

        // Off by default: it adds a prompt, so venues opt in rather than inherit one.
        /// <summary>Asks the host to confirm a song that any singer already has queued, or that anyone
        /// sang within <see cref="DuplicateSongWindowHours"/>. Off by default.</summary>
        /// <remarks>A singer asking again for a song they already have queued is refused outright,
        /// whatever this says.</remarks>
        public bool WarnOnDuplicateSong { get; set; }

        /// <summary>How far back, in hours, a song sung earlier counts as a duplicate. Only read when
        /// <see cref="WarnOnDuplicateSong"/> is on.</summary>
        public int DuplicateSongWindowHours { get; set; } = 4;

        /// <summary>Refuses a song another singer already has queued, without asking the host. Off by
        /// default.</summary>
        /// <remarks>Checked before <see cref="WarnOnDuplicateSong"/>, so while it is on that warning
        /// is only ever about a song sung recently.</remarks>
        public bool RefuseSongQueuedForAnotherSinger { get; set; }

        /// <summary>How many songs a singer may have queued for a remote sign-up to be taken. Zero,
        /// the default, is no limit.</summary>
        /// <remarks>Counts every song the singer has queued, however it got there, but refuses only
        /// remote sign-ups: the host can always add one more.</remarks>
        public int RemoteSongLimit { get; set; }

        /// <summary>Minutes a singer may sit in the queue with no songs queued before they are taken
        /// out of it. Zero, the default, is off.</summary>
        /// <remarks>The wait starts when they run out (or join with none) and starts again if they
        /// add a song. The singer on the mic and the one the console has selected are never removed. Only the queue is left: the singer and
        /// their history stay.</remarks>
        public int RemoveIdleSingersAfterMinutes { get; set; }

        /// <summary>Whether the console's singer queue shows how long each singer with no songs has
        /// before <see cref="RemoveIdleSingersAfterMinutes"/> takes them out. On by default.</summary>
        /// <remarks>Only the host sees it; nothing shows while removal is off.</remarks>
        public bool ShowIdleSingerCountdown { get; set; } = true;

        // MIGRATION: SkipSingerPlaces (unread) -> SkipSteps; remove at contracts 2.0 (released plugins still load against it)
        /// <summary>No longer read: Skip follows <see cref="SkipSteps"/>, which replaced it for every
        /// venue. How far Skip used to move the singer up next (places, or to the end at zero).</summary>
        /// <remarks>Kept so a plugin built against it still loads.</remarks>
        public int SkipSingerPlaces { get; set; }

        /// <summary>What the console's Skip does to the singer up next, by how many times they have
        /// been skipped since they last sang. Null, or no steps, is the host's default: down 1 place, then behind the first singer who hasn't sung tonight, then to the end.</summary>
        /// <remarks>Their songs go with them. The count is the host's, kept in memory for the run.
        /// Added in contracts 1.7.0.</remarks>
        public SkipSteps? SkipSteps { get; set; }

        // MIGRATION: venue PromptBeforeRemovingSinger (read once at startup) -> App Settings; remove at contracts 2.0,
        //   after RemovalPromptsMigration is gone
        /// <summary>No longer read: asking before a singer is removed is the host's own setting now
        /// (App Settings → Interface), one answer for every venue.</summary>
        /// <remarks>Kept so a venue saved before the move still says what it said, which is carried
        /// into App Settings once, and so a plugin built against it still loads.</remarks>
        public bool PromptBeforeRemovingSinger { get; set; } = true;

        // MIGRATION: venue PromptBeforeRemovingPerformance (read once at startup) -> App Settings; remove at contracts 2.0,
        //   after RemovalPromptsMigration is gone
        /// <summary>No longer read, as <see cref="PromptBeforeRemovingSinger"/>: asking before a queued
        /// song is removed.</summary>
        public bool PromptBeforeRemovingPerformance { get; set; } = true;

        // MIGRATION: ClearQueueOnClose (unread) -> the Close/Restart question at shutdown; remove at contracts 2.0
        /// <summary>No longer read: whether the queue was emptied when KHost closed.</summary>
        /// <remarks>Closing KHost now asks the host (Close clears the queue and its songs, Restart
        /// keeps them), so no venue decides it. Kept so a plugin built against it still loads.</remarks>
        public bool ClearQueueOnClose { get; set; } = true;

        // MIGRATION: ClearQueuedSongsOnClose (unread) -> the Close/Restart question at shutdown; remove at contracts 2.0
        /// <summary>No longer read, as <see cref="ClearQueueOnClose"/>: whether queued songs were
        /// deleted when KHost closed.</summary>
        public bool? ClearQueuedSongsOnClose { get; set; }

        // MIGRATION: RemoveUnsungSingersOnClose (unread) -> the Close/Restart question at shutdown; remove at contracts 2.0
        /// <summary>No longer read, as <see cref="ClearQueueOnClose"/>: whether singers who never sang
        /// were deleted when KHost closed.</summary>
        public bool RemoveUnsungSingersOnClose { get; set; }

        // Nullable: EF reads venue rows saved before this key existed as null (initializers
        // are ignored for missing JSON keys); callers fall back to a default config.
        /// <summary>This venue's queue rotation rules. Null means the venue has never set any;
        /// callers fall back to the default rotation config.</summary>
        public QueueRotationConfig? QueueRotation { get; set; }

        /// <summary>Shown on screen whenever nothing is playing. Null leaves the screen blank.</summary>
        public Guid? BrandingImageMediaId { get; set; }

        /// <summary>The venue's logo, a library picture drawn small by the Venue logo screen component.
        /// Null shows no venue logo.</summary>
        public Guid? VenueLogoMediaId { get; set; }

        /// <summary>The host's (the KJ company's) logo, a library picture drawn small by the Host logo
        /// screen component. Null shows no host logo.</summary>
        /// <remarks>A venue setting like any other, so a host keeps their own through their overrides
        /// and it follows them to every venue.</remarks>
        public Guid? HostLogoMediaId { get; set; }

        /// <summary>The one ad playlist that may fire. Null means this venue runs no ads.</summary>
        public Guid? AdPoolId { get; set; }

        /// <summary>Which pool break music draws from. Null means the venue has not chosen one.</summary>
        public Guid? BreakMusicPoolId { get; set; }

        /// <summary>What a singer's song does to break music at this venue. Unset is
        /// <see cref="BreakMusicDuringSong.SameTrack"/>, so it needs no backfill.</summary>
        public BreakMusicDuringSong BreakMusicDuringSong { get; set; }

        /// <summary>Brings break music in under a singer's song as it fades out, rather than after
        /// ("Singer break crossfade"). Never into an ad's gap. Off when unset.</summary>
        public bool CrossfadeIntoBreakMusic { get; set; }

        /// <summary>Whether a queued alias is shown. Off when unset, so it needs no backfill.</summary>
        public bool AllowAliases { get; set; }

        // Showing the queue defaults on, so it was backfilled: EF reads a key missing from a stored
        // row as default and ignores the initializer, which would switch it off for every venue
        // that predates it with nothing on screen to say why.

        // MIGRATION: venue-stored AllowGuestRemote -> the queue's sign-up lock, mirrored here for plugins built before the move;
        //   remove at contracts 2.0, with the mirroring in VenuesService and the Ignore in DefaultContext
        /// <summary>Whether guests may sign up for songs from their phones right now.</summary>
        /// <remarks>Not stored: it is the console's lock in the singer queue (open at every launch),
        /// reported here on the selected venue as read through <c>IVenuesService.ReadSelectedVenueAsync</c>
        /// for plugins that read it from the venue. Setting it on a venue changes nothing.</remarks>
        public bool AllowGuestRemote { get; set; } = true;

        /// <summary>Whether a guest who has joined sees the queue, or only their own picks going
        /// in.</summary>
        /// <remarks>Read only wherever it is shown; a guest can never reorder from it. Independent of
        /// sign-ups (<see cref="AllowGuestRemote"/>): a QR code offering <see cref="QrCodeFeatures.QueueView"/>
        /// stays up while they are closed.</remarks>
        public bool ShowQueueToGuests { get; set; } = true;

        // Every marquee setting reads "off" when its key is missing, so it needs no backfill.

        /// <summary>Whether the screen carries a marquee at all.</summary>
        public bool MarqueeEnabled { get; set; }

        /// <summary>How many singers ahead the room is shown. Zero is a message-only marquee.</summary>
        public int MarqueeSingerCount { get; set; }

        /// <summary>The venue's own line, e.g. a drink special. Null shows only singers.</summary>
        public string? MarqueeMessage { get; set; }

        /// <summary>Up-next line; tags like <c>{song}</c> replace per singer. Blank uses a default.</summary>
        public string? MarqueeEntryFormat { get; set; }

        /// <summary>Up-next line for a singer with no song queued; tags as the entry format. Blank uses
        /// a default that shows their place in the queue.</summary>
        public string? MarqueeNoSongFormat { get; set; }

        /// <summary>Which edge of the screen the marquee band sits against.</summary>
        public MarqueePosition MarqueePosition { get; set; }

        /// <summary>The marquee's band. Null takes the theme's shadow, then the screen's own.</summary>
        public string? MarqueeBackgroundColor { get; set; }

        /// <summary>The marquee's words and its "Up next" label. Null takes the theme's text, then the screen's own.</summary>
        public string? MarqueeTextColor { get; set; }

        /// <summary>Text height in pixels; zero takes the screen's own size, em-sizing the rest.</summary>
        public int MarqueeFontSizePixels { get; set; }

        /// <summary>Pixels a second; zero takes the screen's own speed, not a lap time.</summary>
        public int MarqueeScrollSpeed { get; set; }

        /// <summary>Pins "Up next" at the leading edge, unscrolled; a modifier, not a style.</summary>
        public bool MarqueePinLabel { get; set; }

        /// <summary>Shows the line once per pass: it crosses the whole band before coming round
        /// again, instead of repeating back to back to fill the band. Off is the tiled band.</summary>
        public bool MarqueeOncePerPass { get; set; }

        /// <summary>Percent of the band that is color rather than picture; null takes the screen's
        /// own default, which is what most venues want. Unlike the pixel and speed settings above,
        /// zero is a real choice (fully transparent), so it cannot double as "unset".</summary>
        public int? MarqueeBackgroundOpacity { get; set; }

        /// <summary>Singer names in the marquee. Null takes the theme's primary, then the screen's own.</summary>
        public string? MarqueeSingerColor { get; set; }

        /// <summary>Song titles in the marquee. Null takes the theme's highlight, then the screen's own.</summary>
        public string? MarqueeSongColor { get; set; }

        /// <summary>The marquee's divider. Null takes the theme's primary, then a faint marquee text.</summary>
        public string? MarqueeDividerColor { get; set; }

        /// <summary>Dot is the zero value, so an old row defaults there — today's look.</summary>
        public MarqueeDividerShape MarqueeDividerShape { get; set; }

        /// <summary>Takes the marquee down while someone is singing, paused mid-song included, and
        /// puts it back between singers. An ad or an idle screen keeps it. Off when unset.</summary>
        public bool MarqueeHideDuringSong { get; set; }

        /// <summary>The visualization playlist drawn under a playing song's words when the song has
        /// no picture of its own. Null, or a playlist with no entries, leaves black.</summary>
        /// <remarks>Null when unset, so a venue that has never been asked needs no backfill. Only a
        /// display that draws the words itself shows one; burned-in words stay on black.</remarks>
        public Guid? VisualisationPlaylistId { get; set; }

        /// <summary>What the screen shows while nothing plays. The placeholder image when unset.</summary>
        public IdleScreen IdleScreen { get; set; }

        /// <summary>The visualization playlist drawn on the screen while nothing plays when
        /// <see cref="IdleScreen"/> is <see cref="Models.IdleScreen.Visualization"/>, one entry each time
        /// the screen goes idle. Null shows the placeholder image; read for no other choice.</summary>
        /// <remarks>Picked apart from <see cref="VisualisationPlaylistId"/>. Null when unset, so a venue
        /// that has never been asked needs no backfill. Only the local screen draws one; video entries are
        /// passed over, and a playlist with nothing else to draw shows the placeholder image. The "Up
        /// next" card sits over it.</remarks>
        public Guid? IdleVisualisationPlaylistId { get; set; }

        /// <summary>What a CD+G song's words play over: the disc's own background (the zero value, also for
        /// a venue saved before the setting existed) or the venue's.</summary>
        /// <remarks>Only the local screen draws a CD+G itself, so only it shows the venue's background
        /// through one; every other display keeps the disc's. What shows through is what a timed-lyric
        /// song gets under its words. Added in contracts 1.8.0.</remarks>
        public CdgBackground CdgBackground { get; set; }

        /// <summary>Whether the "Up next" card goes up by itself after each singer's song, as if the host
        /// pressed the button.</summary>
        /// <remarks>Five seconds after the song ends, or after the ads that follow it; nothing goes up if the
        /// next song starts first, or the host already put the card up. Off by default.</remarks>
        public bool AutoAnnounceNextSinger { get; set; }

        /// <summary>What the "Up next" card is drawn over. Over when unset.</summary>
        public NextSingerBackground NextSingerBackground { get; set; }

        /// <summary>Which plugin's QR code shows; null (default) means none shown until chosen.</summary>
        public string? QrCodeSource { get; set; }

        /// <summary>Corner the code sits in; null reads as "no preference", not bottom-right.</summary>
        public OverlayCorner? QrCodeCorner { get; set; }

        /// <summary>How big it is drawn. Null takes medium.</summary>
        public QrCodeSize? QrCodeSize { get; set; }

        /// <summary>Hides the code while someone sings; off when unset, so vanishing is default.</summary>
        public bool QrCodeHideDuringSong { get; set; }

        /// <summary>Quiet zone in modules (what a scanner measures); zero takes the screen's own.</summary>
        public int QrCodeSafeZone { get; set; }

        /// <summary>Inset from the edges, as a percent of the shorter side, so it scales by screen.</summary>
        public double QrCodeOffset { get; set; }

        /// <summary>How the placeholder image fills the screen, or null for the image's own answer.</summary>
        /// <remarks>An override only: the media row's own scaling still answers otherwise.</remarks>
        public ImageScaling? BrandingImageScaling { get; set; }

        /// <summary>Whether the screen names what's playing between singers. Off when unset.</summary>
        public bool BreakMusicCardEnabled { get; set; }

        /// <summary>Which corner names it; null takes bottom-left, not the QR's bottom-right.</summary>
        public OverlayCorner? BreakMusicCardCorner { get; set; }

        /// <summary>What the screen shows of where the words are in the song: nothing, the outro
        /// once the last word is sung, or who sings where across the whole song. Off when unset.</summary>
        /// <remarks>Only a display that draws the words itself shows it; burned-in words go without.</remarks>
        public LyricProgress LyricProgress { get; set; }

        /// <summary>Which edge of the screen the lyric progress sits against.</summary>
        public LyricProgressPosition LyricProgressPosition { get; set; }

        /// <summary>How big the lyric progress is drawn. Null takes medium.</summary>
        public LyricProgressSize? LyricProgressSize { get; set; }

        /// <summary>Where everything on the screen goes, how big, and when. Null for a venue that has
        /// never saved one: its placement then comes from the older settings above (marquee
        /// position, QR corner and size, break music card corner, lyric progress position and size,
        /// and the two "hide during song" switches), which a saved layout also writes back.</summary>
        public ScreenLayout? ScreenLayout { get; set; }

        // The venue's theme: four colors every screen color below falls back to when the venue
        // leaves its own unset. Each is #rrggbb, or null for none; a color with neither its own
        // setting nor its theme color takes the screen's own.

        /// <summary>The theme's main color: the marquee divider, and the main color of a
        /// visualization that respects the venue's theme.</summary>
        public string? ThemePrimaryColor { get; set; }

        /// <summary>The theme's accent: sung words, singer names, and a respecting visualization's
        /// light color.</summary>
        public string? ThemeHighlightColor { get; set; }

        /// <summary>The theme's text color: unsung words and the text of every card and band.</summary>
        public string? ThemeTextColor { get; set; }

        /// <summary>The theme's dark color: the screen's background, outlines, the panels behind
        /// cards and bands, and a respecting visualization's dark color.</summary>
        public string? ThemeShadowColor { get; set; }

        /// <summary>Behind everything the screen draws. Null takes the theme's shadow.</summary>
        public string? ScreenBackgroundColor { get; set; }

        /// <summary>Sung words, where the song's timing names no color. Null takes the theme's highlight.</summary>
        public string? LyricsSungColor { get; set; }

        /// <summary>Words not yet sung, where the timing names no color. Null takes the theme's text.</summary>
        public string? LyricsUnsungColor { get; set; }

        /// <summary>The edge round every word. Null takes the theme's shadow.</summary>
        public string? LyricsOutlineColor { get; set; }

        /// <summary>The title card a song opens on. Null takes the theme's text.</summary>
        public string? IntroTextColor { get; set; }

        /// <summary>The edge round the title card's words. Null takes the theme's shadow.</summary>
        public string? IntroOutlineColor { get; set; }

        /// <summary>The "Up next" card's words. Null takes the theme's text.</summary>
        public string? NextSingerTextColor { get; set; }

        /// <summary>The singer's name on the "Up next" card. Null takes the theme's highlight.</summary>
        public string? NextSingerNameColor { get; set; }

        /// <summary>The panel behind the "Up next" card. Null takes the theme's shadow.</summary>
        public string? NextSingerPanelColor { get; set; }

        /// <summary>How solid the "Up next" card's panel is, 0–100. Null is the card's own 62.</summary>
        public int? NextSingerPanelOpacity { get; set; }

        /// <summary>How much the picture behind the "Up next" card's panel is blurred. Off when unset.</summary>
        public NextSingerPanelBlur NextSingerPanelBlur { get; set; }

        /// <summary>The line round the "Up next" card's panel. None when unset.</summary>
        public NextSingerPanelEdge NextSingerPanelEdge { get; set; }

        /// <summary>That line's color. Null takes the theme's text.</summary>
        public string? NextSingerPanelEdgeColor { get; set; }

        /// <summary>The edge round each of the "Up next" card's words. None when unset.</summary>
        public NextSingerWordEdge NextSingerWordEdge { get; set; }

        /// <summary>That edge's color. Null takes the theme's shadow.</summary>
        public string? NextSingerWordEdgeColor { get; set; }

        /// <summary>Draws the card's "Up next" label and song line at full strength rather than faded
        /// behind the name. Faded when unset.</summary>
        public bool NextSingerFullStrengthLines { get; set; }

        /// <summary>How big the singer's name is on the "Up next" card. Medium when unset.</summary>
        public NextSingerNameSize NextSingerNameSize { get; set; }

        /// <summary>The words of the card naming what plays between singers. Null takes the theme's text.</summary>
        public string? BreakMusicCardTextColor { get; set; }

        /// <summary>The panel behind that card. Null takes the theme's shadow.</summary>
        public string? BreakMusicCardBackgroundColor { get; set; }

        /// <summary>The frame round a QR code, its quiet zone: keep it light, or phones may not read
        /// the code. Null takes the theme's text.</summary>
        public string? QrCodeFrameColor { get; set; }

        /// <summary>The words under a QR code, on its frame. Null takes the theme's shadow.</summary>
        public string? QrCodeCaptionColor { get; set; }

        /// <summary>An independent copy, including its own <see cref="QueueRotation"/>,
        /// <see cref="ScreenLayout"/>, <see cref="LyricWordReplacements"/> and <see cref="SkipSteps"/>; changing one never affects
        /// the other.</summary>
        public VenueSettings Clone()
        {
            var clone = (VenueSettings)MemberwiseClone();

            clone.QueueRotation = QueueRotation?.Clone();
            clone.ScreenLayout = ScreenLayout?.Clone();
            clone.LyricWordReplacements = LyricWordReplacements?.Clone();
            clone.SkipSteps = SkipSteps?.Clone();

            return clone;
        }
    }
}
