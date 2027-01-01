using System.ComponentModel.DataAnnotations;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Common.Chronography;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Playback;

namespace KHost.UserInterface.Models;

public class EditVenueModel : IValidatableObject
{
    public static readonly int[] DuplicateWindowOptions = [1, 2, 4, 8, 12];

    /// <summary>The idle-singer waits a host picks from, in minutes; 0 is Off.</summary>
    public static readonly int[] IdleSingerMinutesOptions = [0, 1, 5, 10, 15, 20, 25, 30];

    /// <summary>The places a "Down N places" skip step can move a singer.</summary>
    public static readonly int[] SkipStepPlacesOptions = [1, 2, 3, 4, 5];

    // The screen's own default look: today's opacity, and the singer/song color with nothing
    // chosen, which is the same one color as the band's own text.
    private const int DefaultMarqueeBackgroundOpacity = 82;

    /// <summary>What a venue turning the marquee on for the first time is offered.</summary>
    private const int DefaultMarqueeSingerCount = 3;

    /// <summary>Matches the screen's own default, so the dialog opens on what the room is seeing.</summary>
    private const int DefaultMarqueeFontSizePixels = 28;

    /// <summary>The marquee's text sizes on offer, in pixels: small, medium (the screen's own) and large.</summary>
    public static readonly IReadOnlyList<int> MarqueeTextSizes = [20, DefaultMarqueeFontSizePixels, 40];

    public static string MarqueeTextSizeName(int pixels)
        => pixels < DefaultMarqueeFontSizePixels ? "Small" : pixels > DefaultMarqueeFontSizePixels ? "Large" : "Medium";

    /// <summary>Also the screen's own, for the same reason.</summary>
    private const int DefaultMarqueeScrollSpeed = 90;

    // The one field named differently from the setting it writes.
    private static readonly IReadOnlyDictionary<string, string> _renamedSettings = new Dictionary<string, string>
    {
        [nameof(Layout)] = nameof(Venue.VenueSettings.ScreenLayout),
    };

    /// <summary>Every field that writes a venue setting, with the setting's name: a field is named as
    /// its setting, so a field added for a new setting is on this list (and overridable by a host)
    /// with nothing else to do. The venue's own name, notes and switch are not settings.</summary>
    public static IReadOnlyDictionary<string, string> SettingsKeys { get; } = typeof(EditVenueModel).GetProperties()
        .Where(p => p.CanRead && p.CanWrite)
        .Select(p => (Field: p.Name, Key: _renamedSettings.GetValueOrDefault(p.Name, p.Name)))
        .Where(pair => typeof(Venue.VenueSettings).GetProperty(pair.Key) is not null)
        .ToDictionary(pair => pair.Field, pair => pair.Key);

    public Guid Id { get; set; } = Guid.NewGuid();

    [Required(ErrorMessage = "Name is required.")]
    [MaxLength(32, ErrorMessage = "Name cannot exceed 32 characters.")]
    public string Name { get; set; } = "";

    [MaxLength(255, ErrorMessage = "Notes cannot exceed 255 characters.")]
    public string Notes { get; set; } = "";

    public bool Enabled { get; set; } = true;

    public bool ShowEstimatedWaitTime { get; set; } = true;
    public bool TippingEnabled { get; set; } = true;
    public bool WarnOnDuplicateSong { get; set; }
    public int DuplicateSongWindowHours { get; set; } = 4;
    public bool RefuseSongQueuedForAnotherSinger { get; set; }

    [Range(0, 99, ErrorMessage = "Between 0 and 99; 0 is no limit.")]
    public int RemoteSongLimit { get; set; }
    public int RemoveIdleSingersAfterMinutes { get; set; }
    public bool ShowIdleSingerCountdown { get; set; } = true;

    /// <summary>What Skip does on a singer's 1st, 2nd, … skip since they last sang; the last step
    /// repeats. Copies of the venue's steps (or the default three), never fewer than one.</summary>
    public List<SkipStep> SkipSteps { get; set; } = SkipStepsDefault();

    /// <summary>Off for a venue never asked, which is why the setting needed no backfill.</summary>
    public bool AllowAliases { get; set; }

    public bool ShowQueueToGuests { get; set; } = true;

    public QueueRotationConfig QueueRotation { get; set; } = new();

    /// <summary>Empty is "none chosen", which is what a select with a blank first option posts.</summary>
    public Guid? BreakMusicPoolId { get; set; }
    public BreakMusicDuringSong BreakMusicDuringSong { get; set; }
    public bool CrossfadeIntoBreakMusic { get; set; }
    public Guid? AdPoolId { get; set; }
    public Guid? BrandingImageMediaId { get; set; }
    public Guid? VenueLogoMediaId { get; set; }
    public Guid? HostLogoMediaId { get; set; }

    // Three is only the dialog's starting point. A venue saved before the marquee existed has no
    // key here and reads back as zero, a valid message-only band, not something to correct.
    [Range(0, 20, ErrorMessage = "Show between 0 and 20 singers.")]
    public int MarqueeSingerCount { get; set; } = 3;

    [MaxLength(255, ErrorMessage = "The marquee message cannot exceed 255 characters.")]
    public string? MarqueeMessage { get; set; }

    [MaxLength(255, ErrorMessage = "The entry format cannot exceed 255 characters.")]
    public string? MarqueeEntryFormat { get; set; }

    [MaxLength(255, ErrorMessage = "The no-song format cannot exceed 255 characters.")]
    public string? MarqueeNoSongFormat { get; set; }

    public string? MarqueeBackgroundColor { get; set; }
    public string? MarqueeTextColor { get; set; }

    [Range(12, 96, ErrorMessage = "Text size must be between 12 and 96 pixels.")]
    public int MarqueeFontSizePixels { get; set; } = 28;

    [Range(15, 400, ErrorMessage = "Scroll speed must be between 15 and 400 pixels per second.")]
    public int MarqueeScrollSpeed { get; set; } = 90;

    public bool MarqueePinLabel { get; set; }

    public bool MarqueeOncePerPass { get; set; }

    // Unlike font size/scroll speed, zero is a real opacity (fully transparent), so this cannot
    // reuse "zero means the screen decides" — the dialog shows the screen's own default resolved,
    // the same way it already does for the two colors below.
    [Range(0, 100, ErrorMessage = "Opacity must be between 0 and 100 percent.")]
    public int MarqueeBackgroundOpacity { get; set; } = 82;

    public string? MarqueeSingerColor { get; set; }
    public string? MarqueeSongColor { get; set; }
    public string? MarqueeDividerColor { get; set; }

    // Every color below is #rrggbb, or null for "from the theme", which is itself null for "the
    // screen's own".
    public string? ThemePrimaryColor { get; set; }
    public string? ThemeHighlightColor { get; set; }
    public string? ThemeTextColor { get; set; }
    public string? ThemeShadowColor { get; set; }
    public string? ScreenBackgroundColor { get; set; }
    public string? LyricsSungColor { get; set; }
    public string? LyricsUnsungColor { get; set; }
    public string? LyricsOutlineColor { get; set; }
    public string? IntroTextColor { get; set; }
    public string? IntroOutlineColor { get; set; }
    public string? NextSingerTextColor { get; set; }
    public string? NextSingerNameColor { get; set; }
    public string? NextSingerPanelColor { get; set; }
    public string? NextSingerPanelEdgeColor { get; set; }
    public string? NextSingerWordEdgeColor { get; set; }
    public string? BreakMusicCardTextColor { get; set; }
    public string? BreakMusicCardBackgroundColor { get; set; }
    public string? QrCodeFrameColor { get; set; }
    public string? QrCodeCaptionColor { get; set; }
    public MarqueeDividerShape MarqueeDividerShape { get; set; }

    /// <summary>The plugin whose code this venue shows, or null for none. Null is the default.</summary>
    public string? QrCodeSource { get; set; }

    /// <summary>The visualization playlist under a song's words; null leaves black.</summary>
    public Guid? VisualisationPlaylistId { get; set; }

    /// <summary>What the screen shows while nothing plays; the placeholder image for a new venue too.</summary>
    public IdleScreen IdleScreen { get; set; }

    /// <summary>The visualization playlist drawn while nothing plays, read only when
    /// <see cref="IdleScreen"/> is a visualization; null shows the placeholder image.</summary>
    public Guid? IdleVisualisationPlaylistId { get; set; }

    /// <summary>What a CD+G song's words play over on the local screen; the disc's own for a new venue too.</summary>
    public CdgBackground CdgBackground { get; set; }

    public NextSingerBackground NextSingerBackground { get; set; }

    public bool AutoAnnounceNextSinger { get; set; }

    /// <summary>The "Up next" card's panel opacity, 0–100; the card's own 62 when never set.</summary>
    public int NextSingerPanelOpacity { get; set; } = NextSingerCardLook.DefaultPanelOpacity;
    public NextSingerPanelBlur NextSingerPanelBlur { get; set; }
    public NextSingerPanelEdge NextSingerPanelEdge { get; set; }
    public NextSingerWordEdge NextSingerWordEdge { get; set; }
    public bool NextSingerFullStrengthLines { get; set; }
    public NextSingerNameSize NextSingerNameSize { get; set; }

    /// <summary>Null takes the image's own answer, which is what a venue that never asks gets.</summary>
    public ImageScaling? BrandingImageScaling { get; set; }

    /// <summary>When this venue's night ends; shown as 4:00 am for a venue that never chose.</summary>
    public TimeOnly NightEndsAt { get; set; } = ShowNight.DefaultEndsAt;

    // Matches LyricsOffset.MaxMilliseconds: past it the words would not move further, so it is refused.
    [Range(-2000, 2000, ErrorMessage = "Between -2000 and 2000 ms.")]
    public int LyricsOffsetMilliseconds { get; set; }

    /// <summary>How long a stop fades the song out, in seconds: one of <see cref="StopFade.Choices"/>,
    /// five for a venue that never chose.</summary>
    public double StopFadeSeconds { get; set; } = StopFade.DefaultSeconds;

    /// <summary>"Stop after the last lyric": seconds after the last sung word, one of
    /// <see cref="OutroStop.Choices"/>; zero is off.</summary>
    public int OutroStopSeconds { get; set; }

    /// <summary>How long break music fades down and up, in seconds: one of
    /// <see cref="BreakMusicFade.Choices"/>, one and a half for a venue that never chose.</summary>
    public double BreakMusicFadeSeconds { get; set; } = BreakMusicFade.DefaultSeconds;

    /// <summary>Where the backing voices start on a song nobody has mixed, 0–100; full for a venue
    /// that never chose.</summary>
    [Range(0, 100, ErrorMessage = "Between 0 and 100%.")]
    public int DefaultBackingVolume { get; set; } = AudioMix.DefaultBackingVolume;

    public bool ColorBlindFriendlyLyrics { get; set; }

    /// <summary>Whether Now Playing shows this venue's lyrics offset with buttons to tune it.</summary>
    public bool ShowLyricsOffsetControl { get; set; }

    /// <summary>The least run-up before a song's first words, in seconds: one of
    /// <see cref="LeadInGrace.Choices"/>; zero is off.</summary>
    public int LeadInGraceSeconds { get; set; }

    /// <summary>Whether the host adds lead-ins the timed lyrics left out.</summary>
    public bool DynamicLeadIns { get; set; }

    /// <summary>The pause before a line that earns it a host-added lead-in, in seconds: one of
    /// <see cref="LeadInPause.Choices"/>, three for a venue that never chose.</summary>
    public int DynamicLeadInPauseSeconds { get; set; } = LeadInPause.DefaultSeconds;

    /// <summary>Whether the word list is applied to this venue's lyrics.</summary>
    public bool LyricWordFilterEnabled { get; set; }

    /// <summary>The words this venue replaces, as edited: its own list, or the built-in one for a
    /// venue that never saved its own (saving that unchanged keeps it following the built-in one).</summary>
    public List<LyricWordReplacement> LyricWordReplacements { get; set; } = LyricWordFilter.BuiltIn();

    /// <summary>Kept as saved, a number naming no style included, as App Settings read it.</summary>
    public SongControlStyle SongControlStyle { get; set; }

    public bool ShowPreviewPanel { get; set; } = true;

    public EstimatedWaitRounding EstimatedWaitRounding { get; set; }

    /// <summary>One of <see cref="EstimatedWaitGap.Choices"/>.</summary>
    public int EstimatedWaitGapSeconds { get; set; }

    /// <summary>Never blank: an unset mode shows as the local library.</summary>
    public string DefaultSearchMode { get; set; } = SearchModes.Local;

    /// <summary>What the lyric progress draws; where, how big and when is <see cref="Layout"/>'s.</summary>
    public LyricProgress LyricProgress { get; set; }

    /// <summary>Where each item goes on the screen, how big, and at which moments: the venue's own
    /// layout, or the one its older placement settings describe. Saving writes those settings back
    /// from it, so the layout is the one place placement is edited.</summary>
    public ScreenLayout Layout { get; set; } = ScreenLayouts.Resolve(new Venue.VenueSettings());

    /// <summary>White around the code, in its own modules. Zero takes the screen's own.</summary>
    public int QrCodeSafeZone { get; set; }

    /// <summary>What the dialog opens on. Null <paramref name="venue"/> is Add, which starts from
    /// every default above, on the built-in Basic Backgrounds and with no placeholder image.</summary>
    public static EditVenueModel From(Venue? venue)
    {
        if (venue is null)
            return new EditVenueModel { VisualisationPlaylistId = VisualisationPlaylist.DefaultId };

        var settings = venue.Settings;
        var layout = ScreenLayouts.Resolve(settings);

        return new EditVenueModel
        {
            Id = venue.Id,
            Name = venue.Name,
            Notes = venue.Notes,
            Enabled = venue.Enabled,
            ShowEstimatedWaitTime = settings.ShowEstimatedWaitTime,
            VisualisationPlaylistId = settings.VisualisationPlaylistId,
            IdleScreen = settings.IdleScreen,
            IdleVisualisationPlaylistId = settings.IdleVisualisationPlaylistId,
            CdgBackground = settings.CdgBackground,
            TippingEnabled = settings.TippingEnabled,
            WarnOnDuplicateSong = settings.WarnOnDuplicateSong,
            // Venues saved before this setting existed read back 0, which is not an option.
            DuplicateSongWindowHours = DuplicateWindowOptions.Contains(settings.DuplicateSongWindowHours)
                ? settings.DuplicateSongWindowHours
                : 4,
            RefuseSongQueuedForAnotherSinger = settings.RefuseSongQueuedForAnotherSinger,
            RemoteSongLimit = settings.RemoteSongLimit,
            RemoveIdleSingersAfterMinutes = IdleSingerMinutesOptions.Contains(settings.RemoveIdleSingersAfterMinutes)
                ? settings.RemoveIdleSingersAfterMinutes
                : 0,
            ShowIdleSingerCountdown = settings.ShowIdleSingerCountdown,
            // Copies, so Cancel discards edits to the steps along with the rest of the model.
            SkipSteps = [.. SkipStepRules.StepsOrDefault(settings.SkipSteps).Select(Tidy)],
            AllowAliases = settings.AllowAliases,
            ShowQueueToGuests = settings.ShowQueueToGuests,
            // Clone so Cancel discards rotation edits along with the rest of the model.
            QueueRotation = settings.QueueRotation?.Clone() ?? new(),
            BreakMusicPoolId = settings.BreakMusicPoolId,
            BreakMusicDuringSong = settings.BreakMusicDuringSong,
            CrossfadeIntoBreakMusic = settings.CrossfadeIntoBreakMusic,
            AdPoolId = settings.AdPoolId,
            BrandingImageMediaId = settings.BrandingImageMediaId,
            VenueLogoMediaId = settings.VenueLogoMediaId,
            HostLogoMediaId = settings.HostLogoMediaId,

            Layout = layout,
            // Zero is ambiguous (never set vs. a deliberate message-only band) except while the
            // marquee is off, so the suggestion stands until the venue places it once.
            MarqueeSingerCount = layout.Find(ScreenItem.Marquee).Slot != ScreenSlot.Off
                ? settings.MarqueeSingerCount
                : DefaultMarqueeSingerCount,
            MarqueeMessage = settings.MarqueeMessage,
            MarqueeEntryFormat = settings.MarqueeEntryFormat,
            MarqueeNoSongFormat = settings.MarqueeNoSongFormat,
            MarqueeBackgroundColor = OwnUnlessOldDefault(settings.MarqueeBackgroundColor, ScreenColorDefaults.MarqueeBackground),
            MarqueeTextColor = OwnUnlessOldDefault(settings.MarqueeTextColor, ScreenColorDefaults.MarqueeText),
            // Zero is "the screen decides", which a number input cannot say. It shows the size the
            // screen would pick instead, and saving it back changes nothing.
            // A size saved before the three were offered shows as the nearest of them.
            MarqueeFontSizePixels = MarqueeTextSizes.MinBy(size => Math.Abs(size - (settings.MarqueeFontSizePixels > 0
                ? settings.MarqueeFontSizePixels
                : DefaultMarqueeFontSizePixels))),
            MarqueeScrollSpeed = settings.MarqueeScrollSpeed > 0
                ? settings.MarqueeScrollSpeed
                : DefaultMarqueeScrollSpeed,
            MarqueePinLabel = settings.MarqueePinLabel,
            MarqueeOncePerPass = settings.MarqueeOncePerPass,
            // Null is "the screen decides", which a number input cannot say either.
            MarqueeBackgroundOpacity = settings.MarqueeBackgroundOpacity ?? DefaultMarqueeBackgroundOpacity,
            MarqueeSingerColor = OwnUnlessOldDefault(settings.MarqueeSingerColor, ScreenColorDefaults.MarqueeText),
            MarqueeSongColor = OwnUnlessOldDefault(settings.MarqueeSongColor, ScreenColorDefaults.MarqueeText),
            MarqueeDividerColor = OwnUnlessOldDefault(settings.MarqueeDividerColor, ScreenColorDefaults.MarqueeText),
            ThemePrimaryColor = ScreenColors.HexOrNull(settings.ThemePrimaryColor),
            ThemeHighlightColor = ScreenColors.HexOrNull(settings.ThemeHighlightColor),
            ThemeTextColor = ScreenColors.HexOrNull(settings.ThemeTextColor),
            ThemeShadowColor = ScreenColors.HexOrNull(settings.ThemeShadowColor),
            ScreenBackgroundColor = ScreenColors.HexOrNull(settings.ScreenBackgroundColor),
            LyricsSungColor = ScreenColors.HexOrNull(settings.LyricsSungColor),
            LyricsUnsungColor = ScreenColors.HexOrNull(settings.LyricsUnsungColor),
            LyricsOutlineColor = ScreenColors.HexOrNull(settings.LyricsOutlineColor),
            IntroTextColor = ScreenColors.HexOrNull(settings.IntroTextColor),
            IntroOutlineColor = ScreenColors.HexOrNull(settings.IntroOutlineColor),
            NextSingerTextColor = ScreenColors.HexOrNull(settings.NextSingerTextColor),
            NextSingerNameColor = ScreenColors.HexOrNull(settings.NextSingerNameColor),
            NextSingerPanelColor = ScreenColors.HexOrNull(settings.NextSingerPanelColor),
            NextSingerPanelEdgeColor = ScreenColors.HexOrNull(settings.NextSingerPanelEdgeColor),
            NextSingerWordEdgeColor = ScreenColors.HexOrNull(settings.NextSingerWordEdgeColor),
            BreakMusicCardTextColor = ScreenColors.HexOrNull(settings.BreakMusicCardTextColor),
            BreakMusicCardBackgroundColor = ScreenColors.HexOrNull(settings.BreakMusicCardBackgroundColor),
            QrCodeFrameColor = ScreenColors.HexOrNull(settings.QrCodeFrameColor),
            QrCodeCaptionColor = ScreenColors.HexOrNull(settings.QrCodeCaptionColor),
            MarqueeDividerShape = settings.MarqueeDividerShape,

            // Null is "no preference", which a select cannot show. It offers what a code would take
            // anyway, and saving that back changes nothing.
            QrCodeSource = settings.QrCodeSource,
            BrandingImageScaling = settings.BrandingImageScaling,
            NightEndsAt = settings.NightEndsAt ?? ShowNight.DefaultEndsAt,
            LyricsOffsetMilliseconds = Math.Clamp(settings.LyricsOffsetMilliseconds, -2000, 2000),
            // The nearest the select offers, so a fade carried from a hand-edited App Setting still shows.
            StopFadeSeconds = StopFade.NearestChoice(settings.StopFadeSeconds ?? StopFade.DefaultSeconds),
            OutroStopSeconds = OutroStop.Of(settings),
            // The nearest the select offers, so a fade carried from a hand-edited App Setting still shows.
            BreakMusicFadeSeconds = BreakMusicFade.NearestChoice(settings.BreakMusicFadeSeconds ?? BreakMusicFade.DefaultSeconds),
            DefaultBackingVolume = DefaultBacking.Of(settings),
            ColorBlindFriendlyLyrics = settings.ColorBlindFriendlyLyrics,
            ShowLyricsOffsetControl = settings.ShowLyricsOffsetControl,
            // The nearest the select offers, so a grace carried from a hand-edited App Setting still shows.
            LeadInGraceSeconds = LeadInGrace.NearestChoice(settings.LeadInGraceSeconds),
            DynamicLeadIns = settings.DynamicLeadIns,
            DynamicLeadInPauseSeconds = LeadInPause.Of(settings),
            LyricWordFilterEnabled = settings.LyricWordFilterEnabled,
            // Copies, so Cancel discards edits to the rows along with the rest of the model.
            LyricWordReplacements = [.. LyricWordFilter.WordsOf(settings).Select(w => new LyricWordReplacement { Word = w.Word, Replacement = w.Replacement })],
            SongControlStyle = settings.SongControlStyle,
            ShowPreviewPanel = settings.ShowPreviewPanel,
            // A number naming no choice opens as Off, as App Settings read it, so the select never opens blank.
            EstimatedWaitRounding = Enum.IsDefined(settings.EstimatedWaitRounding) ? settings.EstimatedWaitRounding : EstimatedWaitRounding.Off,
            // The nearest the select offers, as the queue counts it, so a hand-edited number still shows.
            EstimatedWaitGapSeconds = EstimatedWaitGap.NearestChoice(settings.EstimatedWaitGapSeconds),
            DefaultSearchMode = SearchModes.OrDefault(settings.DefaultSearchMode),
            NextSingerBackground = settings.NextSingerBackground,
            AutoAnnounceNextSinger = settings.AutoAnnounceNextSinger,
            // The nearest the select offers, so a hand-edited number still shows as a choice.
            NextSingerPanelOpacity = NextSingerCardPresets.OpacityChoices.MinBy(choice =>
                Math.Abs(choice - (settings.NextSingerPanelOpacity ?? NextSingerCardLook.DefaultPanelOpacity))),
            NextSingerPanelBlur = settings.NextSingerPanelBlur,
            NextSingerPanelEdge = settings.NextSingerPanelEdge,
            NextSingerWordEdge = settings.NextSingerWordEdge,
            NextSingerFullStrengthLines = settings.NextSingerFullStrengthLines,
            NextSingerNameSize = settings.NextSingerNameSize,
            LyricProgress = settings.LyricProgress,
            QrCodeSafeZone = settings.QrCodeSafeZone,
        };
    }

    /// <summary>Writes every field back onto <paramref name="venue"/>. Applied to a copy by the
    /// caller, not the caller's own instance, so a save the host backs out of has touched nothing.
    /// </summary>
    public void ApplyTo(Venue venue)
    {
        venue.Name = Name;
        venue.Notes = Notes;
        venue.Enabled = Enabled;
        venue.Settings.ShowEstimatedWaitTime = ShowEstimatedWaitTime;
        venue.Settings.VisualisationPlaylistId = VisualisationPlaylistId;
        venue.Settings.IdleScreen = IdleScreen;
        venue.Settings.IdleVisualisationPlaylistId = IdleVisualisationPlaylistId;
        venue.Settings.CdgBackground = CdgBackground;
        venue.Settings.TippingEnabled = TippingEnabled;
        venue.Settings.WarnOnDuplicateSong = WarnOnDuplicateSong;
        venue.Settings.DuplicateSongWindowHours = DuplicateSongWindowHours;
        venue.Settings.RefuseSongQueuedForAnotherSinger = RefuseSongQueuedForAnotherSinger;
        venue.Settings.RemoteSongLimit = RemoteSongLimit;
        venue.Settings.RemoveIdleSingersAfterMinutes = RemoveIdleSingersAfterMinutes;
        venue.Settings.ShowIdleSingerCountdown = ShowIdleSingerCountdown;
        // Never saved empty: a list with no steps is read as the default anyway.
        venue.Settings.SkipSteps = new Abstractions.Models.SkipSteps { Steps = SkipSteps.Count > 0 ? [.. SkipSteps.Select(Tidy)] : SkipStepsDefault() };
        venue.Settings.AllowAliases = AllowAliases;
        venue.Settings.ShowQueueToGuests = ShowQueueToGuests;
        venue.Settings.QueueRotation = QueueRotation;
        venue.Settings.BreakMusicPoolId = BreakMusicPoolId;
        venue.Settings.BreakMusicDuringSong = BreakMusicDuringSong;
        venue.Settings.CrossfadeIntoBreakMusic = CrossfadeIntoBreakMusic;
        venue.Settings.AdPoolId = AdPoolId;
        venue.Settings.BrandingImageMediaId = BrandingImageMediaId;
        venue.Settings.VenueLogoMediaId = VenueLogoMediaId;
        venue.Settings.HostLogoMediaId = HostLogoMediaId;
        venue.Settings.MarqueeSingerCount = Math.Clamp(MarqueeSingerCount, 0, 20);
        venue.Settings.MarqueeMessage = MarqueeMessage;
        venue.Settings.MarqueeEntryFormat = MarqueeEntryFormat;
        venue.Settings.MarqueeNoSongFormat = string.IsNullOrWhiteSpace(MarqueeNoSongFormat) ? null : MarqueeNoSongFormat;
        venue.Settings.MarqueeBackgroundColor = ScreenColors.HexOrNull(MarqueeBackgroundColor);
        venue.Settings.MarqueeTextColor = ScreenColors.HexOrNull(MarqueeTextColor);
        venue.Settings.MarqueeFontSizePixels = Math.Clamp(MarqueeFontSizePixels, 12, 96);
        venue.Settings.MarqueeScrollSpeed = Math.Clamp(MarqueeScrollSpeed, 15, 400);
        venue.Settings.MarqueePinLabel = MarqueePinLabel;
        venue.Settings.MarqueeOncePerPass = MarqueeOncePerPass;
        venue.Settings.MarqueeBackgroundOpacity = Math.Clamp(MarqueeBackgroundOpacity, 0, 100);
        venue.Settings.MarqueeSingerColor = ScreenColors.HexOrNull(MarqueeSingerColor);
        venue.Settings.MarqueeSongColor = ScreenColors.HexOrNull(MarqueeSongColor);
        venue.Settings.MarqueeDividerColor = ScreenColors.HexOrNull(MarqueeDividerColor);
        venue.Settings.ThemePrimaryColor = ScreenColors.HexOrNull(ThemePrimaryColor);
        venue.Settings.ThemeHighlightColor = ScreenColors.HexOrNull(ThemeHighlightColor);
        venue.Settings.ThemeTextColor = ScreenColors.HexOrNull(ThemeTextColor);
        venue.Settings.ThemeShadowColor = ScreenColors.HexOrNull(ThemeShadowColor);
        venue.Settings.ScreenBackgroundColor = ScreenColors.HexOrNull(ScreenBackgroundColor);
        venue.Settings.LyricsSungColor = ScreenColors.HexOrNull(LyricsSungColor);
        venue.Settings.LyricsUnsungColor = ScreenColors.HexOrNull(LyricsUnsungColor);
        venue.Settings.LyricsOutlineColor = ScreenColors.HexOrNull(LyricsOutlineColor);
        venue.Settings.IntroTextColor = ScreenColors.HexOrNull(IntroTextColor);
        venue.Settings.IntroOutlineColor = ScreenColors.HexOrNull(IntroOutlineColor);
        venue.Settings.NextSingerTextColor = ScreenColors.HexOrNull(NextSingerTextColor);
        venue.Settings.NextSingerNameColor = ScreenColors.HexOrNull(NextSingerNameColor);
        venue.Settings.NextSingerPanelColor = ScreenColors.HexOrNull(NextSingerPanelColor);
        venue.Settings.NextSingerPanelEdgeColor = ScreenColors.HexOrNull(NextSingerPanelEdgeColor);
        venue.Settings.NextSingerWordEdgeColor = ScreenColors.HexOrNull(NextSingerWordEdgeColor);
        venue.Settings.BreakMusicCardTextColor = ScreenColors.HexOrNull(BreakMusicCardTextColor);
        venue.Settings.BreakMusicCardBackgroundColor = ScreenColors.HexOrNull(BreakMusicCardBackgroundColor);
        venue.Settings.QrCodeFrameColor = ScreenColors.HexOrNull(QrCodeFrameColor);
        venue.Settings.QrCodeCaptionColor = ScreenColors.HexOrNull(QrCodeCaptionColor);
        venue.Settings.MarqueeDividerShape = MarqueeDividerShape;
        venue.Settings.QrCodeSource = QrCodeSource;
        venue.Settings.BrandingImageScaling = BrandingImageScaling;
        venue.Settings.NightEndsAt = NightEndsAt;
        venue.Settings.LyricsOffsetMilliseconds = LyricsOffsetMilliseconds;
        // Left unset at the default, so a venue nobody touched keeps following it.
        venue.Settings.StopFadeSeconds = StopFadeSeconds == StopFade.DefaultSeconds ? null : StopFadeSeconds;
        // Seconds in use are also what the dashboard toggle turns back on after an Off.
        if (OutroStopSeconds != OutroStop.Of(venue.Settings))
            OutroStop.Set(venue.Settings, OutroStopSeconds);
        venue.Settings.BreakMusicFadeSeconds = BreakMusicFadeSeconds == BreakMusicFade.DefaultSeconds ? null : BreakMusicFadeSeconds;
        venue.Settings.DefaultBackingVolume = DefaultBackingVolume == AudioMix.DefaultBackingVolume ? null : DefaultBackingVolume;
        venue.Settings.ColorBlindFriendlyLyrics = ColorBlindFriendlyLyrics;
        venue.Settings.ShowLyricsOffsetControl = ShowLyricsOffsetControl;
        venue.Settings.LeadInGraceSeconds = LeadInGrace.Honored(LeadInGraceSeconds);
        venue.Settings.DynamicLeadIns = DynamicLeadIns;
        // Left unset at the default, so a venue nobody touched keeps following it.
        LeadInPause.Set(venue.Settings, DynamicLeadInPauseSeconds);
        venue.Settings.LyricWordFilterEnabled = LyricWordFilterEnabled;
        // A row with no word replaces nothing, so it is not kept. The built-in list, unchanged, is
        // left unset, so the venue keeps following it as it grows.
        var words = LyricWordReplacements
            .Select(w => new LyricWordReplacement { Word = w.Word.Trim(), Replacement = w.Replacement.Trim() })
            .Where(w => w.Word.Length > 0)
            .ToList();
        venue.Settings.LyricWordReplacements = LyricWordFilter.IsBuiltIn(words) ? null : new LyricWordReplacements { Words = words };
        venue.Settings.SongControlStyle = SongControlStyle;
        venue.Settings.ShowPreviewPanel = ShowPreviewPanel;
        venue.Settings.EstimatedWaitRounding = EstimatedWaitRounding;
        venue.Settings.EstimatedWaitGapSeconds = EstimatedWaitGapSeconds;
        // Left unset for the local library, so a venue nobody touched keeps following the default.
        venue.Settings.DefaultSearchMode = SearchModes.OrDefault(DefaultSearchMode) == SearchModes.Local ? null : DefaultSearchMode;
        venue.Settings.NextSingerBackground = NextSingerBackground;
        venue.Settings.AutoAnnounceNextSinger = AutoAnnounceNextSinger;
        // The card's own opacity stays unset, so a venue nobody touched keeps following the default.
        venue.Settings.NextSingerPanelOpacity = NextSingerPanelOpacity == NextSingerCardLook.DefaultPanelOpacity
            ? null
            : Math.Clamp(NextSingerPanelOpacity, 0, 100);
        venue.Settings.NextSingerPanelBlur = NextSingerPanelBlur;
        venue.Settings.NextSingerPanelEdge = NextSingerPanelEdge;
        venue.Settings.NextSingerWordEdge = NextSingerWordEdge;
        venue.Settings.NextSingerFullStrengthLines = NextSingerFullStrengthLines;
        venue.Settings.NextSingerNameSize = NextSingerNameSize;
        venue.Settings.LyricProgress = LyricProgress;
        venue.Settings.QrCodeSafeZone = QrCodeSafeZone;

        // A copy, so a later edit in a still-open dialog never reaches the saved venue. The older
        // placement settings follow it, for anything that still reads them (the edge margins, kept
        // in the layout, write the QR code's old offset for its corner).
        venue.Settings.ScreenLayout = Layout.Copy();
        ScreenLayouts.WriteLegacy(venue.Settings, Layout);
    }

    private static List<SkipStep> SkipStepsDefault() => SkipStepRules.Default().Steps;

    // A copy with places kept to the choices offered, so a hand-edited value never opens blank.
    private static SkipStep Tidy(SkipStep step) => new()
    {
        Kind = Enum.IsDefined(step.Kind) ? step.Kind : SkipStepKind.ToEnd,
        Places = Math.Clamp(step.Places, 1, 5),
    };

    /// <summary>The venue setting <paramref name="field"/> writes, or null for a field that is not one.</summary>
    public static string? SettingsKeyOf(string field) => SettingsKeys.GetValueOrDefault(field);

    /// <summary>A word-list row is one word: the filter matches sung words one at a time, so a phrase
    /// would never be found.</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var phrase = LyricWordReplacements.Select(w => w.Word.Trim()).FirstOrDefault(word => word.Any(char.IsWhiteSpace));
        if (phrase is not null)
            yield return new ValidationResult($"One word per row: \u201c{phrase}\u201d is more than one.", [nameof(LyricWordReplacements)]);
    }

    /// <summary>Whether the layout puts <paramref name="item"/> anywhere on the screen.</summary>
    public bool Places(ScreenItem item) => Layout.Find(item).Slot != ScreenSlot.Off;

    // The dialog used to save the screen's own marquee colors whenever a venue was saved, a picker
    // having no empty state; read back, they would pin the band against the theme for good.
    // MIGRATION: marquee colors the dialog once saved as the screen's own defaults -> unset (follows the venue theme);
    //   remove when no supported update path starts before 2.0.0
    private static string? OwnUnlessOldDefault(string? stored, string oldDefault)
        => ScreenColors.HexOrNull(stored) is { } own && own != oldDefault ? own : null;
}
