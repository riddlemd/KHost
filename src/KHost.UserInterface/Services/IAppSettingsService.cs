using KHost.Abstractions.Models;
using KHost.Common.Chronography;
using KHost.Domain.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.MediaProviders;
using KHost.Domain.Services.Playback;
using KHost.Domain.Services.VideoEncoding;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Services;

/// <summary>The machine-level settings the App Settings page edits, as one snapshot.</summary>
public sealed record AppSettings
{
    public string? FFmpegPath { get; set; }
    public string? MediaDirectory { get; set; }

    public double StopFadeSeconds { get; set; } = 5;

    /// <summary>Seconds a song plays on past its last sung word before it stops with the
    /// <see cref="StopFadeSeconds"/> fade; zero lets every outro run out. One of
    /// <see cref="OutroStopChoices"/>.</summary>
    public int OutroStopSeconds { get; set; }
    public int SegmentSeconds { get; set; } = 2;

    /// <summary>The frame height a CD+G is scaled into; one of <see cref="GraphicsScaling.Heights"/>,
    /// <see cref="GraphicsScaling.Off"/> for its native size.</summary>
    public int GraphicsScaleHeight { get; set; } = GraphicsScaling.DefaultHeight;

    /// <summary>Whether songs are encoded on the graphics chip, on the processor, or on the chip
    /// when this machine has one that works.</summary>
    public VideoEncoderPreference VideoEncoder { get; set; } = VideoEncoderPreference.Auto;

    /// <summary>How long an ad runs when its playlist entry and the media itself say nothing.</summary>
    /// <remarks>A still with no voiceover; a video ad runs its own length regardless. One of
    /// <see cref="AdDurationChoices"/>.</remarks>
    public double AdDefaultDurationSeconds { get; set; } = DefaultAdDurationSeconds;
    public int MediaPageSize { get; set; } = DefaultPageSize;
    public int UsersPageSize { get; set; } = DefaultPageSize;
    public int UserGroupsPageSize { get; set; } = DefaultPageSize;
    public int TipsPageSize { get; set; } = DefaultPageSize;
    public int VenuesPageSize { get; set; } = DefaultPageSize;
    public int PerformanceHistoryPageSize { get; set; } = DefaultPerformanceHistoryPageSize;

    /// <summary>Where the backing voices start on an unmixed multi-track song.</summary>
    /// <remarks>The lead vocal has none; a singer is there to replace it and starts silent.</remarks>
    public int BackingVocalVolume { get; set; } = AudioMix.DefaultBackingVolume;

    /// <summary>The least run-up, in seconds, before the first words of a song whose words the
    /// screen draws; zero for none.</summary>
    /// <remarks>One of <see cref="LeadInGraceChoices"/>.</remarks>
    public int LeadInGraceSeconds { get; set; }

    /// <summary>Whether the host adds a lead-in to a line the timed lyrics left without one.</summary>
    /// <remarks>Off by default: it changes how every provider's songs look.</remarks>
    public bool DynamicLeadIns { get; set; }

    /// <summary>The silence before a line, in seconds, that earns it a host-added lead-in.</summary>
    /// <remarks>One of <see cref="DynamicLeadInPauseChoices"/>.</remarks>
    public int DynamicLeadInPauseSeconds { get; set; } = LeadInGenerator.DefaultLongPauseSeconds;

    /// <summary>Whether the host moves apart timed-lyric colours a colour-blind viewer would confuse.</summary>
    /// <remarks>Off by default: it changes how some songs' colours look to everyone.</remarks>
    public bool ColorBlindFriendlyLyrics { get; set; }

    /// <summary>How far the words are moved against the music, in milliseconds; positive shows them later.</summary>
    /// <remarks>For a display whose picture and sound arrive out of step. Within
    /// <see cref="LyricsOffset.MaxMilliseconds"/> either way.</remarks>
    public int LyricsOffsetMilliseconds { get; set; }

    /// <summary>Whether Now Playing shows the lyrics offset with buttons to tune it during a song.</summary>
    /// <remarks>Off by default: most rooms never need an offset, and the header has little room.</remarks>
    public bool ShowLyricsOffsetControl { get; set; }

    /// <summary>Which shape the key, tempo and vocal controls take. Presentation only.</summary>
    /// <remarks>Both shapes drive the same underlying values.</remarks>
    public SongControlStyle SongControlStyle { get; set; } = SongControlStyle.Sliders;

    /// <summary>How exactly the Singer Queue states each singer's estimated wait. Presentation
    /// only: the estimate itself is unchanged, and its hover text keeps the exact figure.</summary>
    public EstimatedWaitRounding EstimatedWaitRounding { get; set; } = EstimatedWaitRounding.Off;

    /// <summary>Seconds added to a singer's estimated wait for each singer ahead of them: the
    /// changeover (calling the name, the walk up, the song loading) that song lengths alone leave
    /// out. Zero leaves the estimate as the songs alone. One of <see cref="EstimatedWaitGapChoices"/>.</summary>
    public int EstimatedWaitGapSeconds { get; set; }

    /// <summary>Whether a click on the dimmed area around a dialog closes it, as Esc does.</summary>
    /// <remarks>Off by default: a stray click beside a dialog should not cost the host what they had open.
    /// An edit dialog with changes still asks first, as it does on Esc.</remarks>
    public bool CloseDialogsOnOutsideClick { get; set; }

    /// <summary>Asks for confirmation before a singer is removed from the queue.</summary>
    /// <remarks>On by default. The host's own habit at the console, so one answer for every venue.</remarks>
    public bool PromptBeforeRemovingSinger { get; set; } = true;

    /// <summary>Asks for confirmation before a queued song is removed.</summary>
    /// <remarks>On by default, as <see cref="PromptBeforeRemovingSinger"/>.</remarks>
    public bool PromptBeforeRemovingPerformance { get; set; } = true;

    /// <summary>Opens a screen at startup, for a host running the same room nightly.</summary>
    /// <remarks>Off by default: a machine with no second display puts the screen over the console.</remarks>
    public bool LaunchScreenOnStartup { get; set; }

    /// <summary>Downloads a new version in the background at launch and installs it the next time KHost starts;
    /// off, a new version is only announced. Checked once a run, at launch, either way.</summary>
    /// <remarks>On by default. Read as KHost starts, so a change applies from the next start.</remarks>
    public bool AutomaticUpdates { get; set; } = true;

    /// <summary>Beta: suggests music-channel gain and low/mid/high moves at the mixer for each song.</summary>
    /// <remarks>Off by default. Off hides the Now Playing button and measures nothing.</remarks>
    public bool MixerHelp { get; set; }

    /// <summary>Beta: lets a host mark a queued KaraFun song to play its short version.</summary>
    /// <remarks>Off by default. Off hides every short-version control and works out no plans.</remarks>
    public bool ShortMode { get; set; }

    /// <summary>The local time of day one show night ends and the next begins: tips, songs sung
    /// tonight and the first-time boost count from it.</summary>
    /// <remarks>4:00 am by default, so a show running past midnight stays one night.</remarks>
    public TimeOnly NightEndsAt { get; set; } = ShowNight.DefaultEndsAt;

    /// <summary>Which mode Song Search starts in: a loaded provider's <c>SourceName</c> (Local
    /// included, via <see cref="LocalSearchMode"/>), or <see cref="RememberLastSearchMode"/> to
    /// start in whatever mode was last picked.</summary>
    /// <remarks>A mode naming a provider no longer loaded falls back to Local — the search panel's
    /// call, since only it knows which providers are loaded right now.</remarks>
    public string DefaultSearchMode { get; set; } = LocalSearchMode;

    /// <summary>The break music provider every venue plays from, by its <c>SourceName</c>.</summary>
    /// <remarks>Until saved here it reads as whichever provider is active, so the first save
    /// keeps what the room already hears.</remarks>
    public string? BreakMusicProvider { get; set; }

    /// <summary>How long break music takes to fade, down and back up, for every provider.</summary>
    /// <remarks>One of <see cref="BreakMusicFadeChoices"/>.</remarks>
    public double BreakMusicFadeSeconds { get; set; } = BreakMusicService.ServiceOptions.DefaultFadeDuration.TotalSeconds;

    /// <summary>Break music comes back on the next track after a song, not where it left off.</summary>
    public bool BreakMusicSkipAfterSong { get; set; }

    /// <summary>The shipped visualisation playlist a venue starts on when it is added.</summary>
    /// <remarks>A venue already made keeps the playlist it names.</remarks>
    public VenueBackgrounds NewVenueBackgrounds { get; set; } = VenueBackgrounds.Basic;

    /// <summary>The library image a venue shows while nothing plays when it is added; null leaves
    /// its screen blank.</summary>
    /// <remarks>A venue already made keeps its own.</remarks>
    public Guid? NewVenuePlaceholderImageId { get; set; }

    /// <summary>How that image fills a new venue's screen; null takes the image's own answer.</summary>
    public ImageScaling? NewVenuePlaceholderImageScaling { get; set; }

    /// <summary>The screen launched at startup is named this, so it reclaims its own window.</summary>
    public const string StartupScreenName = "Screen 1";

    /// <summary>The <see cref="DefaultSearchMode"/> value meaning "always start in the local
    /// library" — today's behaviour.</summary>
    /// <remarks>Equal to <see cref="LocalMediaProvider"/>'s own SourceName, so the search panel
    /// treats a configured default exactly like any other provider pick.</remarks>
    public const string LocalSearchMode = nameof(LocalMediaProvider);

    /// <summary>The <see cref="DefaultSearchMode"/> value meaning "start in whatever mode was last
    /// picked", persisted per machine rather than per venue.</summary>
    public const string RememberLastSearchMode = "Remember";

    /// <summary>The graces the page offers, off first, ending at the longest the screen honours.</summary>
    public static readonly IReadOnlyList<int> LeadInGraceChoices = [0, 5, (int)LeadInGrace.MaxSeconds];

    /// <summary>The pauses the page offers, shortest first.</summary>
    public static readonly IReadOnlyList<int> DynamicLeadInPauseChoices = [1, 2, 3, 4, 5];

    public const double DefaultAdDurationSeconds = 10;

    /// <summary>The default durations the page offers, shortest first.</summary>
    public static readonly IReadOnlyList<double> AdDurationChoices = [5, 10, 15, 20, 25, 30];

    // An ad entry's own duration: long enough to read and short enough that the room does not
    // turn back to its drinks, and the whole point of the setting is that a venue disagrees.
    public const double MinAdDurationSeconds = 1;
    public const double MaxAdDurationSeconds = 300;

    public const int DefaultPageSize = 25;
    // Lower than a full page's: this list lives in a dialog whose table is capped at 500px.
    public const int DefaultPerformanceHistoryPageSize = 10;
    public const int MinPageSize = 1;
    public const int MaxPageSize = 500;

    /// <summary>The break music fades the page offers, shortest first; none cuts at once.</summary>
    /// <remarks>Short: a suspend waits out the fade before the singer is heard.</remarks>
    public static readonly IReadOnlyList<double> BreakMusicFadeChoices = [0, 0.5, 1, 1.5, 2, 3, 4, 5];

    /// <summary>The fades the page offers, shortest first; none is no fade at all.</summary>
    /// <remarks>The stop waits out the whole fade before the queue moves on, so a long one is dead air.</remarks>
    public static readonly IReadOnlyList<double> StopFadeChoices = [0, 1, 2, 3, 4, 5, 6, 8, 10, 15, 20, 30];

    /// <summary>Off, then changeovers from half a minute to five.</summary>
    public static readonly IReadOnlyList<int> EstimatedWaitGapChoices = [0, 30, 60, 90, 120, 180, 240, 300];

    /// <summary>Off, then each whole second up to <see cref="OutroStop.MaxSeconds"/>.</summary>
    public static readonly IReadOnlyList<int> OutroStopChoices = [.. Enumerable.Range(0, OutroStop.MaxSeconds + 1)];

    // Below one second is no segment at all; past ten, a seek or a key change waits a whole
    // segment before the screen has anything to play.
    public const int MinSegmentSeconds = 1;
    public const int MaxSegmentSeconds = 10;
}

public interface IAppSettingsService
{
    /// <summary>The effective values: deployment defaults with the overlay applied.</summary>
    AppSettings Current { get; }

    /// <summary>A change to a startup-only setting was saved and waits for a restart.</summary>
    bool RestartRequired { get; }

    /// <summary>The directory used in place of a blank <see cref="AppSettings.MediaDirectory"/>.</summary>
    string DefaultMediaDirectory { get; }

    /// <summary>Writes the overlay.</summary>
    Task<AppSettingsSaveResult> SaveAsync(AppSettings settings);

    /// <summary>Saves <see cref="AppSettings.ColorBlindFriendlyLyrics"/> alone, keeping every other
    /// key in the overlay as it is: a one-click toggle must not pin every default with it.</summary>
    Task SaveColorBlindFriendlyLyricsAsync(bool on);

    /// <summary>Saves <see cref="AppSettings.LyricsOffsetMilliseconds"/> alone, clamped, as
    /// <see cref="SaveColorBlindFriendlyLyricsAsync"/> does.</summary>
    Task SaveLyricsOffsetAsync(int milliseconds);

    /// <summary>Saves <see cref="AppSettings.NewVenueBackgrounds"/> alone, keeping every other key in
    /// the overlay as it is.</summary>
    Task SaveNewVenueBackgroundsAsync(VenueBackgrounds backgrounds);

    /// <summary>Saves <see cref="AppSettings.NewVenuePlaceholderImageId"/> and
    /// <see cref="AppSettings.NewVenuePlaceholderImageScaling"/> alone, as
    /// <see cref="SaveNewVenueBackgroundsAsync"/> does.</summary>
    Task SaveNewVenuePlaceholderImageAsync(Guid? mediaId, ImageScaling? scaling);
}

public sealed record AppSettingsSaveResult(bool Saved, string? Error = null);
