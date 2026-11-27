using System.ComponentModel.DataAnnotations;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Common.Display;

namespace KHost.UserInterface.Models;

public class EditVenueModel
{
    public static readonly int[] DuplicateWindowOptions = [1, 2, 4, 8, 12];

    // The screen's own default look: today's opacity, and the singer/song colour with nothing
    // chosen, which is the same one colour as the band's own text.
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
    public bool PromptBeforeRemovingSinger { get; set; } = true;
    public bool PromptBeforeRemovingPerformance { get; set; } = true;
    public bool ClearQueueOnClose { get; set; } = true;
    public bool ClearQueuedSongsOnClose { get; set; } = true;
    public bool RemoveUnsungSingersOnClose { get; set; }

    /// <summary>Off for a venue never asked, which is why the setting needed no backfill.</summary>
    public bool AllowAliases { get; set; }

    public bool AllowGuestRemote { get; set; } = true;

    public bool ShowQueueToGuests { get; set; } = true;

    public QueueRotationConfig QueueRotation { get; set; } = new();

    /// <summary>Empty is "none chosen", which is what a select with a blank first option posts.</summary>
    public Guid? BreakMusicPoolId { get; set; }
    public Guid? AdPoolId { get; set; }
    public Guid? BrandingImageMediaId { get; set; }

    public bool MarqueeEnabled { get; set; }

    // Three is only the dialog's starting point. A venue saved before the marquee existed has no
    // key here and reads back as zero, a valid message-only band, not something to correct.
    [Range(0, 20, ErrorMessage = "Show between 0 and 20 singers.")]
    public int MarqueeSingerCount { get; set; } = 3;

    [MaxLength(255, ErrorMessage = "The marquee message cannot exceed 255 characters.")]
    public string? MarqueeMessage { get; set; }

    [MaxLength(255, ErrorMessage = "The entry format cannot exceed 255 characters.")]
    public string? MarqueeEntryFormat { get; set; }

    public MarqueePosition MarqueePosition { get; set; }

    public string? MarqueeBackgroundColor { get; set; }
    public string? MarqueeTextColor { get; set; }

    [Range(12, 96, ErrorMessage = "Text size must be between 12 and 96 pixels.")]
    public int MarqueeFontSizePixels { get; set; } = 28;

    [Range(15, 400, ErrorMessage = "Scroll speed must be between 15 and 400 pixels per second.")]
    public int MarqueeScrollSpeed { get; set; } = 90;

    public bool MarqueePinLabel { get; set; }

    // Unlike font size/scroll speed, zero is a real opacity (fully transparent), so this cannot
    // reuse "zero means the screen decides" — the dialog shows the screen's own default resolved,
    // the same way it already does for the two colours below.
    [Range(0, 100, ErrorMessage = "Opacity must be between 0 and 100 percent.")]
    public int MarqueeBackgroundOpacity { get; set; } = 82;

    public string? MarqueeSingerColor { get; set; }
    public string? MarqueeSongColor { get; set; }
    public string? MarqueeDividerColor { get; set; }

    // Every colour below is #rrggbb, or null for "from the theme", which is itself null for "the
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
    public string? BreakMusicCardTextColor { get; set; }
    public string? BreakMusicCardBackgroundColor { get; set; }
    public string? QrCodeFrameColor { get; set; }
    public string? QrCodeCaptionColor { get; set; }
    public MarqueeDividerShape MarqueeDividerShape { get; set; }
    public bool MarqueeHideDuringSong { get; set; }

    /// <summary>The plugin whose code this venue shows, or null for none. Null is the default.</summary>
    public string? QrCodeSource { get; set; }

    /// <summary>The visualisation playlist under a song's words; null leaves black.</summary>
    public Guid? VisualisationPlaylistId { get; set; }

    public NextSingerBackground NextSingerBackground { get; set; }

    /// <summary>Null takes the image's own answer, which is what a venue that never asks gets.</summary>
    public ImageScaling? BrandingImageScaling { get; set; }

    public bool BreakMusicCardEnabled { get; set; }

    public OverlayCorner? BreakMusicCardCorner { get; set; }

    /// <summary>Corner and size are not nullable here, unlike how the venue stores them.</summary>
    /// <remarks>The dialog shows what a code would take anyway, so saving back changes nothing.</remarks>
    public OverlayCorner QrCodeCorner { get; set; } = OverlayCorner.BottomRight;

    public QrCodeSize QrCodeSize { get; set; } = QrCodeSize.Medium;

    public LyricProgress LyricProgress { get; set; }

    public LyricProgressPosition LyricProgressPosition { get; set; }

    /// <summary>Not nullable here, unlike how the venue stores it: the dialog shows the size the
    /// screen would draw anyway, so saving back changes nothing.</summary>
    public LyricProgressSize LyricProgressSize { get; set; } = LyricProgressSize.Medium;

    public bool QrCodeHideDuringSong { get; set; }

    /// <summary>White around the code, in its own modules. Zero takes the screen's own.</summary>
    public int QrCodeSafeZone { get; set; }

    /// <summary>Inset from the two edges it sits against, as a percentage of the shorter side.</summary>
    public double QrCodeOffset { get; set; }

    /// <summary>What the dialog opens on. Null <paramref name="venue"/> is Add, which starts from
    /// every default above and on <paramref name="defaults"/>.</summary>
    public static EditVenueModel From(Venue? venue, NewVenueDefaults defaults)
    {
        if (venue is null)
            return new EditVenueModel
            {
                VisualisationPlaylistId = defaults.VisualisationPlaylistId,
                BrandingImageMediaId = defaults.PlaceholderImageMediaId,
                BrandingImageScaling = defaults.PlaceholderImageScaling,
            };

        var settings = venue.Settings;

        return new EditVenueModel
        {
            Id = venue.Id,
            Name = venue.Name,
            Notes = venue.Notes,
            Enabled = venue.Enabled,
            ShowEstimatedWaitTime = settings.ShowEstimatedWaitTime,
            VisualisationPlaylistId = settings.VisualisationPlaylistId,
            TippingEnabled = settings.TippingEnabled,
            WarnOnDuplicateSong = settings.WarnOnDuplicateSong,
            // Venues saved before this setting existed read back 0, which is not an option.
            DuplicateSongWindowHours = DuplicateWindowOptions.Contains(settings.DuplicateSongWindowHours)
                ? settings.DuplicateSongWindowHours
                : 4,
            RefuseSongQueuedForAnotherSinger = settings.RefuseSongQueuedForAnotherSinger,
            RemoteSongLimit = settings.RemoteSongLimit,
            PromptBeforeRemovingSinger = settings.PromptBeforeRemovingSinger,
            PromptBeforeRemovingPerformance = settings.PromptBeforeRemovingPerformance,
            ClearQueueOnClose = settings.ClearQueueOnClose,
            // Shown as what the venue does today: before the split, the queue setting decided both.
            ClearQueuedSongsOnClose = settings.ClearQueuedSongsOnClose ?? settings.ClearQueueOnClose,
            RemoveUnsungSingersOnClose = settings.RemoveUnsungSingersOnClose,
            AllowAliases = settings.AllowAliases,
            AllowGuestRemote = settings.AllowGuestRemote,
            ShowQueueToGuests = settings.ShowQueueToGuests,
            // Clone so Cancel discards rotation edits along with the rest of the model.
            QueueRotation = settings.QueueRotation?.Clone() ?? new(),
            BreakMusicPoolId = settings.BreakMusicPoolId,
            AdPoolId = settings.AdPoolId,
            BrandingImageMediaId = settings.BrandingImageMediaId,

            MarqueeEnabled = settings.MarqueeEnabled,
            // Zero is ambiguous (never set vs. a deliberate message-only band) except while the
            // marquee is off, so the suggestion stands until the venue enables it once.
            MarqueeSingerCount = settings.MarqueeEnabled ? settings.MarqueeSingerCount : DefaultMarqueeSingerCount,
            MarqueeMessage = settings.MarqueeMessage,
            MarqueeEntryFormat = settings.MarqueeEntryFormat,
            MarqueePosition = settings.MarqueePosition,
            MarqueeBackgroundColor = OwnUnlessOldDefault(settings.MarqueeBackgroundColor, ScreenColourDefaults.MarqueeBackground),
            MarqueeTextColor = OwnUnlessOldDefault(settings.MarqueeTextColor, ScreenColourDefaults.MarqueeText),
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
            // Null is "the screen decides", which a number input cannot say either.
            MarqueeBackgroundOpacity = settings.MarqueeBackgroundOpacity ?? DefaultMarqueeBackgroundOpacity,
            MarqueeSingerColor = OwnUnlessOldDefault(settings.MarqueeSingerColor, ScreenColourDefaults.MarqueeText),
            MarqueeSongColor = OwnUnlessOldDefault(settings.MarqueeSongColor, ScreenColourDefaults.MarqueeText),
            MarqueeDividerColor = OwnUnlessOldDefault(settings.MarqueeDividerColor, ScreenColourDefaults.MarqueeText),
            ThemePrimaryColor = ScreenColours.HexOrNull(settings.ThemePrimaryColor),
            ThemeHighlightColor = ScreenColours.HexOrNull(settings.ThemeHighlightColor),
            ThemeTextColor = ScreenColours.HexOrNull(settings.ThemeTextColor),
            ThemeShadowColor = ScreenColours.HexOrNull(settings.ThemeShadowColor),
            ScreenBackgroundColor = ScreenColours.HexOrNull(settings.ScreenBackgroundColor),
            LyricsSungColor = ScreenColours.HexOrNull(settings.LyricsSungColor),
            LyricsUnsungColor = ScreenColours.HexOrNull(settings.LyricsUnsungColor),
            LyricsOutlineColor = ScreenColours.HexOrNull(settings.LyricsOutlineColor),
            IntroTextColor = ScreenColours.HexOrNull(settings.IntroTextColor),
            IntroOutlineColor = ScreenColours.HexOrNull(settings.IntroOutlineColor),
            NextSingerTextColor = ScreenColours.HexOrNull(settings.NextSingerTextColor),
            NextSingerNameColor = ScreenColours.HexOrNull(settings.NextSingerNameColor),
            NextSingerPanelColor = ScreenColours.HexOrNull(settings.NextSingerPanelColor),
            BreakMusicCardTextColor = ScreenColours.HexOrNull(settings.BreakMusicCardTextColor),
            BreakMusicCardBackgroundColor = ScreenColours.HexOrNull(settings.BreakMusicCardBackgroundColor),
            QrCodeFrameColor = ScreenColours.HexOrNull(settings.QrCodeFrameColor),
            QrCodeCaptionColor = ScreenColours.HexOrNull(settings.QrCodeCaptionColor),
            MarqueeDividerShape = settings.MarqueeDividerShape,
            MarqueeHideDuringSong = settings.MarqueeHideDuringSong,

            // Null is "no preference", which a select cannot show. It offers what a code would take
            // anyway, and saving that back changes nothing.
            QrCodeSource = settings.QrCodeSource,
            BrandingImageScaling = settings.BrandingImageScaling,
            NextSingerBackground = settings.NextSingerBackground,
            BreakMusicCardEnabled = settings.BreakMusicCardEnabled,
            BreakMusicCardCorner = settings.BreakMusicCardCorner ?? OverlayCorner.BottomLeft,
            QrCodeCorner = settings.QrCodeCorner ?? OverlayCorner.BottomRight,
            QrCodeSize = settings.QrCodeSize ?? QrCodeSize.Medium,
            LyricProgress = settings.LyricProgress,
            LyricProgressPosition = settings.LyricProgressPosition,
            LyricProgressSize = settings.LyricProgressSize ?? LyricProgressSize.Medium,
            QrCodeHideDuringSong = settings.QrCodeHideDuringSong,
            QrCodeSafeZone = settings.QrCodeSafeZone,
            QrCodeOffset = settings.QrCodeOffset,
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
        venue.Settings.TippingEnabled = TippingEnabled;
        venue.Settings.WarnOnDuplicateSong = WarnOnDuplicateSong;
        venue.Settings.DuplicateSongWindowHours = DuplicateSongWindowHours;
        venue.Settings.RefuseSongQueuedForAnotherSinger = RefuseSongQueuedForAnotherSinger;
        venue.Settings.RemoteSongLimit = RemoteSongLimit;
        venue.Settings.PromptBeforeRemovingSinger = PromptBeforeRemovingSinger;
        venue.Settings.PromptBeforeRemovingPerformance = PromptBeforeRemovingPerformance;
        venue.Settings.ClearQueueOnClose = ClearQueueOnClose;
        venue.Settings.ClearQueuedSongsOnClose = ClearQueuedSongsOnClose;
        venue.Settings.RemoveUnsungSingersOnClose = RemoveUnsungSingersOnClose;
        venue.Settings.AllowAliases = AllowAliases;
        venue.Settings.AllowGuestRemote = AllowGuestRemote;
        venue.Settings.ShowQueueToGuests = ShowQueueToGuests;
        venue.Settings.QueueRotation = QueueRotation;
        venue.Settings.BreakMusicPoolId = BreakMusicPoolId;
        venue.Settings.AdPoolId = AdPoolId;
        venue.Settings.BrandingImageMediaId = BrandingImageMediaId;
        venue.Settings.MarqueeEnabled = MarqueeEnabled;
        venue.Settings.MarqueeSingerCount = Math.Clamp(MarqueeSingerCount, 0, 20);
        venue.Settings.MarqueeMessage = MarqueeMessage;
        venue.Settings.MarqueeEntryFormat = MarqueeEntryFormat;
        venue.Settings.MarqueePosition = MarqueePosition;
        venue.Settings.MarqueeBackgroundColor = ScreenColours.HexOrNull(MarqueeBackgroundColor);
        venue.Settings.MarqueeTextColor = ScreenColours.HexOrNull(MarqueeTextColor);
        venue.Settings.MarqueeFontSizePixels = Math.Clamp(MarqueeFontSizePixels, 12, 96);
        venue.Settings.MarqueeScrollSpeed = Math.Clamp(MarqueeScrollSpeed, 15, 400);
        venue.Settings.MarqueePinLabel = MarqueePinLabel;
        venue.Settings.MarqueeBackgroundOpacity = Math.Clamp(MarqueeBackgroundOpacity, 0, 100);
        venue.Settings.MarqueeSingerColor = ScreenColours.HexOrNull(MarqueeSingerColor);
        venue.Settings.MarqueeSongColor = ScreenColours.HexOrNull(MarqueeSongColor);
        venue.Settings.MarqueeDividerColor = ScreenColours.HexOrNull(MarqueeDividerColor);
        venue.Settings.ThemePrimaryColor = ScreenColours.HexOrNull(ThemePrimaryColor);
        venue.Settings.ThemeHighlightColor = ScreenColours.HexOrNull(ThemeHighlightColor);
        venue.Settings.ThemeTextColor = ScreenColours.HexOrNull(ThemeTextColor);
        venue.Settings.ThemeShadowColor = ScreenColours.HexOrNull(ThemeShadowColor);
        venue.Settings.ScreenBackgroundColor = ScreenColours.HexOrNull(ScreenBackgroundColor);
        venue.Settings.LyricsSungColor = ScreenColours.HexOrNull(LyricsSungColor);
        venue.Settings.LyricsUnsungColor = ScreenColours.HexOrNull(LyricsUnsungColor);
        venue.Settings.LyricsOutlineColor = ScreenColours.HexOrNull(LyricsOutlineColor);
        venue.Settings.IntroTextColor = ScreenColours.HexOrNull(IntroTextColor);
        venue.Settings.IntroOutlineColor = ScreenColours.HexOrNull(IntroOutlineColor);
        venue.Settings.NextSingerTextColor = ScreenColours.HexOrNull(NextSingerTextColor);
        venue.Settings.NextSingerNameColor = ScreenColours.HexOrNull(NextSingerNameColor);
        venue.Settings.NextSingerPanelColor = ScreenColours.HexOrNull(NextSingerPanelColor);
        venue.Settings.BreakMusicCardTextColor = ScreenColours.HexOrNull(BreakMusicCardTextColor);
        venue.Settings.BreakMusicCardBackgroundColor = ScreenColours.HexOrNull(BreakMusicCardBackgroundColor);
        venue.Settings.QrCodeFrameColor = ScreenColours.HexOrNull(QrCodeFrameColor);
        venue.Settings.QrCodeCaptionColor = ScreenColours.HexOrNull(QrCodeCaptionColor);
        venue.Settings.MarqueeDividerShape = MarqueeDividerShape;
        venue.Settings.MarqueeHideDuringSong = MarqueeHideDuringSong;
        venue.Settings.QrCodeSource = QrCodeSource;
        venue.Settings.BrandingImageScaling = BrandingImageScaling;
        venue.Settings.NextSingerBackground = NextSingerBackground;
        venue.Settings.BreakMusicCardEnabled = BreakMusicCardEnabled;
        venue.Settings.BreakMusicCardCorner = BreakMusicCardCorner;
        venue.Settings.QrCodeCorner = QrCodeCorner;
        venue.Settings.QrCodeSize = QrCodeSize;
        venue.Settings.LyricProgress = LyricProgress;
        venue.Settings.LyricProgressPosition = LyricProgressPosition;
        venue.Settings.LyricProgressSize = LyricProgressSize;
        venue.Settings.QrCodeHideDuringSong = QrCodeHideDuringSong;
        venue.Settings.QrCodeSafeZone = QrCodeSafeZone;
        venue.Settings.QrCodeOffset = QrCodeOffset;
    }

    // The dialog used to save the screen's own marquee colours whenever a venue was saved, a picker
    // having no empty state; read back, they would pin the band against the theme for good.
    private static string? OwnUnlessOldDefault(string? stored, string oldDefault)
        => ScreenColours.HexOrNull(stored) is { } own && own != oldDefault ? own : null;
}
