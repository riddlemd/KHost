using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's theme and the color of everything the screen draws.</summary>
public partial class EditVenueTheme
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [CascadingParameter] public EditContext? EditContext { get; set; }

    private const string NoPreset = "none";
    private const string CustomPreset = "custom";

    private string PresetKey
        => (Model.ThemePrimaryColor, Model.ThemeHighlightColor, Model.ThemeTextColor, Model.ThemeShadowColor) is (null, null, null, null)
            ? NoPreset
            : VenueThemePresets.Matching(Model.ThemePrimaryColor, Model.ThemeHighlightColor, Model.ThemeTextColor, Model.ThemeShadowColor)?.Id
                ?? CustomPreset;

    private void PickPreset(ChangeEventArgs e)
    {
        var id = e.Value?.ToString();
        if (id == CustomPreset) return;

        var preset = VenueThemePresets.All.FirstOrDefault(p => p.Id == id);
        Model.ThemePrimaryColor = preset?.Primary;
        Model.ThemeHighlightColor = preset?.Highlight;
        Model.ThemeTextColor = preset?.Text;
        Model.ThemeShadowColor = preset?.Shadow;
        EditContext.NotifyChanged(nameof(EditVenueModel.ThemePrimaryColor));
    }

    private sealed record ThemeRole(string Key, string Label, string Uses, string Starting, Func<string?> Get, Action<string?> Set, string Field);

    private sealed record ElementRow(
        string Key, string Label, Func<string?> Theme, string ThemeName, string ScreenDefault, Func<string?> Get, Action<string?> Set, string Field);

    private sealed record ElementGroup(string Title, IReadOnlyList<ElementRow> Rows, string? Note = null);

    private IReadOnlyList<ThemeRole> ThemeRoles =>
    [
        new("primary", "Primary", "Marquee singers and divider, and a visualisation's main color.", ScreenColorDefaults.ThemePrimary,
            () => Model.ThemePrimaryColor, v => Model.ThemePrimaryColor = v, nameof(EditVenueModel.ThemePrimaryColor)),
        new("highlight", "Highlight", "Sung words, the next singer's name, marquee songs, and a visualisation's light color.", ScreenColorDefaults.ThemeHighlight,
            () => Model.ThemeHighlightColor, v => Model.ThemeHighlightColor = v, nameof(EditVenueModel.ThemeHighlightColor)),
        new("text", "Text", "Unsung words and the text of every card and band.", ScreenColorDefaults.ThemeText,
            () => Model.ThemeTextColor, v => Model.ThemeTextColor = v, nameof(EditVenueModel.ThemeTextColor)),
        new("shadow", "Shadow", "The background, outlines, panels, and a visualisation's dark color.", ScreenColorDefaults.ThemeShadow,
            () => Model.ThemeShadowColor, v => Model.ThemeShadowColor = v, nameof(EditVenueModel.ThemeShadowColor)),
    ];

    private IReadOnlyList<ElementGroup> ElementGroups =>
    [
        new("Screen",
        [
            Row("background", "Background", Shadow, "shadow", ScreenColorDefaults.Background, () => Model.ScreenBackgroundColor, v => Model.ScreenBackgroundColor = v, nameof(EditVenueModel.ScreenBackgroundColor)),
        ]),
        new("Lyrics",
        [
            Row("lyrics-sung", "Sung words", Highlight, "highlight", ScreenColorDefaults.LyricsSung, () => Model.LyricsSungColor, v => Model.LyricsSungColor = v, nameof(EditVenueModel.LyricsSungColor)),
            Row("lyrics-unsung", "Unsung words", Text, "text", ScreenColorDefaults.LyricsUnsung, () => Model.LyricsUnsungColor, v => Model.LyricsUnsungColor = v, nameof(EditVenueModel.LyricsUnsungColor)),
            Row("lyrics-outline", "Outline", Shadow, "shadow", ScreenColorDefaults.LyricsOutline, () => Model.LyricsOutlineColor, v => Model.LyricsOutlineColor = v, nameof(EditVenueModel.LyricsOutlineColor)),
        ], "Only where the song sets none"),
        new("Title card",
        [
            Row("intro-text", "Text", Text, "text", ScreenColorDefaults.IntroText, () => Model.IntroTextColor, v => Model.IntroTextColor = v, nameof(EditVenueModel.IntroTextColor)),
            Row("intro-outline", "Outline", Shadow, "shadow", ScreenColorDefaults.IntroOutline, () => Model.IntroOutlineColor, v => Model.IntroOutlineColor = v, nameof(EditVenueModel.IntroOutlineColor)),
        ]),
        new("“Up next” card",
        [
            Row("next-text", "Text", Text, "text", ScreenColorDefaults.NextSingerText, () => Model.NextSingerTextColor, v => Model.NextSingerTextColor = v, nameof(EditVenueModel.NextSingerTextColor)),
            Row("next-name", "Singer's name", Highlight, "highlight", ScreenColorDefaults.NextSingerName, () => Model.NextSingerNameColor, v => Model.NextSingerNameColor = v, nameof(EditVenueModel.NextSingerNameColor)),
            Row("next-panel", "Panel", Shadow, "shadow", ScreenColorDefaults.NextSingerPanel, () => Model.NextSingerPanelColor, v => Model.NextSingerPanelColor = v, nameof(EditVenueModel.NextSingerPanelColor)),
            Row("next-panel-edge", "Panel edge", Text, "text", ScreenColorDefaults.NextSingerPanelEdge, () => Model.NextSingerPanelEdgeColor, v => Model.NextSingerPanelEdgeColor = v, nameof(EditVenueModel.NextSingerPanelEdgeColor)),
            Row("next-word-edge", "Word edge", Shadow, "shadow", ScreenColorDefaults.NextSingerWordEdge, () => Model.NextSingerWordEdgeColor, v => Model.NextSingerWordEdgeColor = v, nameof(EditVenueModel.NextSingerWordEdgeColor)),
        ]),
        new("Break music card",
        [
            Row("break-text", "Text", Text, "text", ScreenColorDefaults.BreakMusicCardText, () => Model.BreakMusicCardTextColor, v => Model.BreakMusicCardTextColor = v, nameof(EditVenueModel.BreakMusicCardTextColor)),
            Row("break-background", "Panel", Shadow, "shadow", ScreenColorDefaults.BreakMusicCardBackground, () => Model.BreakMusicCardBackgroundColor, v => Model.BreakMusicCardBackgroundColor = v, nameof(EditVenueModel.BreakMusicCardBackgroundColor)),
        ]),
        new("QR code",
        [
            Row("qr-frame", "Frame", Text, "text", ScreenColorDefaults.QrCodeFrame, () => Model.QrCodeFrameColor, v => Model.QrCodeFrameColor = v, nameof(EditVenueModel.QrCodeFrameColor)),
            Row("qr-caption", "Caption", Shadow, "shadow", ScreenColorDefaults.QrCodeCaption, () => Model.QrCodeCaptionColor, v => Model.QrCodeCaptionColor = v, nameof(EditVenueModel.QrCodeCaptionColor)),
        ]),
    ];

    private string? Highlight() => Model.ThemeHighlightColor;
    private string? Text() => Model.ThemeTextColor;
    private string? Shadow() => Model.ThemeShadowColor;

    private static ElementRow Row(string key, string label, Func<string?> theme, string themeName, string screenDefault,
        Func<string?> get, Action<string?> set, string field) => new(key, label, theme, themeName, screenDefault, get, set, field);

    /// <summary>What a color left unset is drawn in, and where that comes from.</summary>
    internal static (string Color, string From) FallbackFor(string? theme, string themeName, string screenDefault)
        => theme is not null ? (theme, $"the theme's {themeName}") : (screenDefault, "the screen's own color");
}
