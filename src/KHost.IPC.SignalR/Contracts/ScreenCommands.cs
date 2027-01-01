using KHost.Abstractions.Models;
using System.Text.Json.Serialization;

namespace KHost.IPC.SignalR.Contracts;

/// <summary>Base for every command the host sends to its own LocalScreen app.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(LoadMediaCommand), "loadMedia")]
[JsonDerivedType(typeof(PlayCommand), "play")]
[JsonDerivedType(typeof(PauseCommand), "pause")]
[JsonDerivedType(typeof(StopCommand), "stop")]
[JsonDerivedType(typeof(SeekCommand), "seek")]
[JsonDerivedType(typeof(SetShortPiecesCommand), "setShortPieces")]
[JsonDerivedType(typeof(SetVolumeCommand), "setVolume")]
[JsonDerivedType(typeof(SetStemVolumeCommand), "setStemVolume")]
[JsonDerivedType(typeof(SetSongVolumeCommand), "setSongVolume")]
[JsonDerivedType(typeof(LoadBackgroundCommand), "loadBackground")]
[JsonDerivedType(typeof(PlayBackgroundCommand), "playBackground")]
[JsonDerivedType(typeof(PauseBackgroundCommand), "pauseBackground")]
[JsonDerivedType(typeof(StopBackgroundCommand), "stopBackground")]
[JsonDerivedType(typeof(MuteBackgroundCommand), "muteBackground")]
[JsonDerivedType(typeof(SetBackgroundVolumeCommand), "setBackgroundVolume")]
[JsonDerivedType(typeof(ShowImageCommand), "showImage")]
[JsonDerivedType(typeof(HideImageCommand), "hideImage")]
[JsonDerivedType(typeof(ShowNextSingerCommand), "showNextSinger")]
[JsonDerivedType(typeof(HideNextSingerCommand), "hideNextSinger")]
[JsonDerivedType(typeof(SetTimedLyricsCommand), "setTimedLyrics")]
[JsonDerivedType(typeof(SetVisualizerCommand), "setVisualizer")]
[JsonDerivedType(typeof(SetScreenThemeCommand), "setScreenTheme")]
[JsonDerivedType(typeof(SetScreenLayoutCommand), "setScreenLayout")]
[JsonDerivedType(typeof(SetScreenComponentCommand), "setScreenComponent")]
[JsonDerivedType(typeof(SetScreenStateCommand), "setScreenState")]
[JsonDerivedType(typeof(SetSystemAudioCommand), "setSystemAudio")]
[JsonDerivedType(typeof(CloseWindowCommand), "closeWindow")]
public abstract class ScreenCommandBase : IScreenCommand { }

/// <summary>Loads one song or clip, ready to play but not playing: a stream to play end to end,
/// stems to mix, or both.</summary>
public sealed class LoadMediaCommand : ScreenCommandBase
{
    /// <summary>The host encodes; the display plays the stream, with no decoder of its own.</summary>
    /// <remarks>Null when nothing was encoded because the display plays the parts itself. Never
    /// null at the same time as <see cref="Stems"/> is empty — that would be a song with nowhere
    /// to come from.</remarks>
    public string? StreamUrl { get; init; }

    /// <summary>Song position the stream's zero maps to; add it before reporting a position.</summary>
    public TimeSpan StreamStartOffset { get; init; }

    /// <summary>Tempo percent the stream was encoded at; scales every position crossing it.</summary>
    public int Tempo { get; init; }

    /// <summary>Stems for a display that mixes them itself; empty when the host already mixed.</summary>
    /// <remarks><see cref="StreamUrl"/> may be set beside these, for a display that turns out not to
    /// mix; when it is null, the stems are the only way the song comes out.</remarks>
    public IReadOnlyList<StemSource> Stems { get; init; } = [];

    /// <summary>The stream is block graphics with no photographic picture (a CD+G), so the screen
    /// scales it without smoothing and keeps the block edges hard.</summary>
    public bool IsGraphicsOnly { get; init; }

    /// <summary>A short version's pieces in song seconds, played back to back (Beta: short mode);
    /// null plays the song as it is.</summary>
    /// <remarks>Only with <see cref="Stems"/>: the page mixes them and jumps between pieces on its
    /// own audio clock. Position, length and seeks are then short time, as are the words the host
    /// sends.</remarks>
    public IReadOnlyList<ShortPiece>? ShortPieces { get; init; }

    /// <summary>The song already loaded, opened again: a key or tempo change, a play during a stop's
    /// fade, or a screen that rejoined. Not a new song, so the "Up next" card stays up through it.</summary>
    public bool Reload { get; init; }

    /// <summary>The whole song's level for the page's own mix, percent of the file's (0-200).</summary>
    /// <remarks>Only with <see cref="Stems"/>: a stream already carries it, baked in by the host.</remarks>
    public int SongVolume { get; init; } = 100;

    /// <summary>A picture the page draws itself over what is behind the song, on the song's clock;
    /// null for a song whose picture, if any, is in the stream.</summary>
    /// <remarks>A CD+G at a venue that shows its own background behind one: the stream is then the
    /// audio alone, and the page keys the disc's background out of the graphics it fetches here.</remarks>
    public ScreenGraphics? Graphics { get; init; }
}

/// <summary>Graphics the screen's page fetches and draws itself, on the song's clock.</summary>
/// <param name="Kind">What the bytes are: <see cref="CdgKind"/>, the only kind so far.</param>
/// <param name="Url">Where the page fetches them; served from the song's stream session.</param>
public sealed record ScreenGraphics(string Kind, string Url)
{
    /// <summary>CD+G subcode packets, 24 bytes each, 300 a second.</summary>
    public const string CdgKind = "cdg";
}

/// <summary>Moves the whole song's level on a display mixing the stems; nothing is re-encoded.</summary>
/// <remarks>Applied after the voices are summed, through a limiter while above 100, so a boost
/// never clips. A display playing a stream ignores it: the host rebuilt that stream instead.</remarks>
public sealed class SetSongVolumeCommand : ScreenCommandBase
{
    /// <summary>Percent of the file's own level, 0-200.</summary>
    public required int Volume { get; init; }
}

/// <summary>Part of a song a short version keeps, in song seconds.</summary>
public sealed record ShortPiece(double From, double To);

/// <summary>Swaps the playing short version's pieces mid-song, for a cut the host switched before it
/// was reached. The page keeps what is sounding and reschedules the rest (Beta: short mode).</summary>
public sealed class SetShortPiecesCommand : ScreenCommandBase
{
    public required IReadOnlyList<ShortPiece> Pieces { get; init; }
}

/// <summary>Moves one voice against the music on a display doing its own mixing.</summary>
/// <remarks>By role rather than by index, because that is how a host asks for it — the lead and the
/// backing are what the console offers. A display with no such stem ignores it.
///
/// <para>This is the whole reason a display mixes: the host's own mix is baked into the stream, so
/// changing it means reopening the stream mid-song. This moves a gain instead.</para></remarks>
public sealed class SetStemVolumeCommand : ScreenCommandBase
{
    /// <summary>Which voice this changes the level of.</summary>
    public required AudioTrackRole Role { get; init; }

    /// <summary>The singer whose lead this moves, matched exactly against a stem's own voice; null
    /// moves the stems of <see cref="Role"/> that carry none.</summary>
    public string? Voice { get; init; }

    /// <summary>Gain against the music, 0-100; the music track itself has no level of its own.</summary>
    public required int Volume { get; init; }
}

/// <summary>Resumes playback from the current position.</summary>
public sealed class PlayCommand : ScreenCommandBase { }

/// <summary>Pauses playback at the current position.</summary>
public sealed class PauseCommand : ScreenCommandBase { }

/// <summary>Stops playback and releases the current song.</summary>
public sealed class StopCommand : ScreenCommandBase
{
    /// <summary>How long to fade before stopping; null or zero stops at once.</summary>
    public TimeSpan? FadeDuration { get; init; }
}

/// <summary>Moves playback to a new position in the current song.</summary>
public sealed class SeekCommand : ScreenCommandBase
{
    /// <summary>The song position to seek to.</summary>
    public required TimeSpan Position { get; init; }
}

/// <summary>Sets the master volume of the current song.</summary>
public sealed class SetVolumeCommand : ScreenCommandBase
{
    /// <summary>Linear gain, 0.0-1.0.</summary>
    public required float Volume { get; init; }
}

/// <summary>Second audio channel for break music and an ad's bed; it has no song position.</summary>
public sealed class LoadBackgroundCommand : ScreenCommandBase
{
    /// <summary>Where the display fetches the background audio.</summary>
    public required string StreamUrl { get; init; }

    /// <summary>Starts as soon as it can play, sparing the caller a second round trip.</summary>
    public bool AutoPlay { get; init; } = true;

    /// <summary>How long a bed that starts playing takes to rise from silence; null starts it at its level.</summary>
    public TimeSpan? FadeIn { get; init; }
}

/// <summary>Resumes the background channel.</summary>
public sealed class PlayBackgroundCommand : ScreenCommandBase { }

/// <summary>Pauses the background channel.</summary>
public sealed class PauseBackgroundCommand : ScreenCommandBase { }

/// <summary>Stops the background channel.</summary>
public sealed class StopBackgroundCommand : ScreenCommandBase
{
    /// <summary>How long to fade before stopping; null or zero stops at once.</summary>
    public TimeSpan? FadeDuration { get; init; }
}

/// <summary>Silences the background channel while it keeps playing, or brings it back up.</summary>
/// <remarks>Break music kept running under a singer: a track that ends meanwhile is followed silently.</remarks>
public sealed class MuteBackgroundCommand : ScreenCommandBase
{
    /// <summary>True takes it down to silence; false brings it back to its level.</summary>
    public bool Muted { get; init; }

    /// <summary>How long the level takes to get there; zero is at once.</summary>
    public TimeSpan Fade { get; init; }
}

/// <summary>Separate from <see cref="SetVolumeCommand"/>: a bed sits under the song's fader.</summary>
public sealed class SetBackgroundVolumeCommand : ScreenCommandBase
{
    /// <summary>Linear gain, 0.0-1.0.</summary>
    public required float Volume { get; init; }
}

/// <summary>Puts a still on screen; no duration, so the host's clock decides when it comes down.</summary>
public sealed class ShowImageCommand : ScreenCommandBase
{
    /// <summary>Where the display fetches the still image.</summary>
    public required string Url { get; init; }

    /// <summary>How the image fills the screen.</summary>
    /// <remarks>Sent with the picture: the screen holds no library to look it up in.</remarks>
    public ImageScaling Scaling { get; init; }

    /// <summary>An ad's still, not the venue's picture: a song loaded over it ends with the venue's
    /// picture put back, never the ad.</summary>
    public bool IsAd { get; init; }

    /// <summary>Set on an ad's still for a screen joining mid-ad whose venue shows a blank while nothing
    /// plays (see <see cref="HideImageCommand.Blank"/>): the ad's end leaves it blank, not on the placeholder.</summary>
    /// <remarks>Rides on the ad rather than a hide ahead of it, which would clear a page still drawing the ad.</remarks>
    public bool Blank { get; init; }
}

/// <summary>Takes the still down.</summary>
public sealed class HideImageCommand : ScreenCommandBase
{
    /// <summary>A song is taking the screen. The screen keeps the picture, hidden, and puts it back
    /// itself when the song stops; false means the picture is gone (a venue with no card).</summary>
    public bool ForSong { get; init; }

    /// <summary>The venue shows a blank screen while nothing plays: neither a picture nor the
    /// placeholder text, until the venue's picture comes back or a hide without it.</summary>
    /// <remarks>An ad's still shows over the blank, which comes back at the ad's end.</remarks>
    public bool Blank { get; init; }
}

/// <summary>Takes the "Up next" card down. Said outright: no picture command clears the card, so it
/// stays up as a song ends and the venue's picture comes back under it.</summary>
public sealed class HideNextSingerCommand : ScreenCommandBase { }

/// <summary>Closes the screen's window as its own close button would, which ends the screen app.</summary>
/// <remarks>Sent by the host that launched the screen when it closes it. A screen that ends this way
/// exits normally, so macOS removes the copy of the app it made for its signature check (about
/// 300 MB); a killed screen left one behind on every launch (#23).</remarks>
public sealed class CloseWindowCommand : ScreenCommandBase { }

/// <summary>Names who is up, put on the screens by a host, between songs or over one.</summary>
/// <remarks>Finished strings, not ids: the screen holds no queue to look a singer up in. It stands
/// until <see cref="HideNextSingerCommand"/> or a new song's load takes it down, so no timer is needed.</remarks>
public sealed class ShowNextSingerCommand : ScreenCommandBase
{
    /// <summary>The name the room should hear, which is the alias where the venue allows one.</summary>
    public required string Singer { get; init; }

    /// <summary>Null for a singer on the list with nothing queued yet: the card names them alone
    /// rather than promising a song that does not exist.</summary>
    public string? Song { get; init; }

    /// <summary>Null where the queued song has no artist recorded.</summary>
    public string? Artist { get; init; }

    /// <summary>What the card is drawn over: the venue's picture, black, or a visualization.</summary>
    public NextSingerBackground Background { get; init; }

    /// <summary>The visualization behind the card, set only with <see cref="NextSingerBackground.Visualisation"/>.</summary>
    /// <remarks>Shaped as a song's would be sent, with no levels: nothing is playing to read them
    /// from. The screen stops it when the card clears.</remarks>
    public SetVisualizerCommand? Visualizer { get; init; }
}

/// <summary>What one run of marquee text is, so the screen can color it without knowing karaoke.</summary>
public enum MarqueeSegmentKind
{
    /// <summary>Template punctuation and literal text; drawn in the band's own text color.</summary>
    Other,

    /// <summary>A singer's name.</summary>
    Singer,

    /// <summary>A song's title or artist.</summary>
    Song,

    /// <summary>The divider between two turns; its text is empty, the glyph is
    /// <see cref="MarqueeContent.DividerGlyph"/>.</summary>
    Separator,
}

/// <summary>One run of the marquee's text, host-composed so the screen never parses a template.</summary>
public sealed class MarqueeSegment
{
    /// <summary>Empty for <see cref="MarqueeSegmentKind.Separator"/>, whose glyph is
    /// <see cref="MarqueeContent.DividerGlyph"/> instead.</summary>
    public required string Text { get; init; }

    public MarqueeSegmentKind Kind { get; init; }
}

/// <summary>The words to draw over this song, or null to draw none.</summary>
/// <remarks>Sent with the load rather than with the transport: it is the whole timing document, so
/// it must not ride a message sent twice a second. The screen holds it until the next load.
///
/// Drawing it is the screen's job entirely — the host sends the words and never learns whether
/// anything was drawn.</remarks>
public sealed class SetTimedLyricsCommand : ScreenCommandBase
{
    /// <summary>The timing, or null when this song has none and the screen should clear what it holds.</summary>
    public required TimedLyrics? Lyrics { get; init; }

    /// <summary>The card naming the song and its singer until the first page of words arrives, or
    /// null for none.</summary>
    /// <remarks>Carried here rather than on its own command because it exists only beside words the
    /// screen draws itself: a picture that carries its own words carries its own intro too. Sent
    /// together, the screen can never hold one song's card over another song's words.</remarks>
    public ScreenIntroCard? Intro { get; init; }

    /// <summary>Seconds the screen holds this song back before its zero when it is played from the
    /// start, with the intro card up and a count-in running; zero for none.</summary>
    /// <remarks>Held only on a play from the very start: a resume, or a play after a seek, starts
    /// where it is. The song's position stays at zero throughout.</remarks>
    public double LeadInSeconds { get; init; }

    /// <summary>These words replace the ones already sent for the song that is loaded, rather than
    /// arriving with a load.</summary>
    /// <remarks>The song carries on under them: a hold already running or already spent stays as it
    /// is, so a replacement never starts the lead-in again or brings the intro card back.</remarks>
    public bool Replacing { get; init; }

    /// <summary>What the venue shows of where these words are in the song, or null for nothing.</summary>
    /// <remarks>Worked out from these words and sent with them, as the intro card is, so the screen
    /// can never hold one song's bars over another song's words.</remarks>
    public ScreenLyricProgress? Progress { get; init; }
}

/// <summary>The venue's <see cref="LyricProgress"/> for one song's words, worked out on the host.</summary>
public sealed class ScreenLyricProgress
{
    /// <summary><see cref="LyricProgress.Outro"/> or <see cref="LyricProgress.Bars"/>; never Off,
    /// which sends no progress at all.</summary>
    public required LyricProgress Mode { get; init; }

    /// <summary>Song position the last word ends at; from there on the song is outro.</summary>
    public required double LastWordSeconds { get; init; }

    /// <summary>The song's length in seconds, or null where it is not known.</summary>
    /// <remarks>Bars are only sent with one. The outro box shows no countdown without one.</remarks>
    public double? DurationSeconds { get; init; }

    /// <summary>Who sings where, one lane per singer in the order they are first heard; empty for
    /// <see cref="LyricProgress.Outro"/>.</summary>
    public IReadOnlyList<ScreenLyricLane> Lanes { get; init; } = [];
}

/// <summary>One singer's stretches of the song, as the console's lanes draw them.</summary>
/// <param name="Color">The singer's color as <c>#rrggbb</c>, or null for the screen's own.</param>
/// <param name="Spans">The stretches sung, in time order and never overlapping.</param>
public sealed record ScreenLyricLane(string? Color, IReadOnlyList<ScreenSungSpan> Spans);

/// <summary>A stretch of the song during which a singer is singing, in song seconds.</summary>
public sealed record ScreenSungSpan(double StartSeconds, double EndSeconds);

/// <summary>Whether the screen draws a music-reactive visualizer under the loaded song's words, which
/// preset, and how.</summary>
/// <remarks>Sent after every load and whenever the program, the venue or its playlist moves, so it is
/// the whole state. The screen also takes it down itself once a stop has faded out. While it is on,
/// exactly one of <see cref="PresetName"/>, <see cref="PresetUrl"/>, <see cref="BuiltIn"/> and
/// <see cref="VideoUrl"/> says what to draw; a preset the screen cannot resolve leaves black.
/// <see cref="Brightness"/> and <see cref="Saturation"/> apply to a video too; <see cref="BarCount"/>,
/// <see cref="Color"/>, <see cref="Sensitivity"/> and <see cref="LevelsUrl"/> do not.</remarks>
public sealed class SetVisualizerCommand : ScreenCommandBase
{
    /// <summary>False takes it down and leaves black behind the words.</summary>
    public required bool Enabled { get; init; }

    /// <summary>One of the presets the screen ships, by name.</summary>
    public string? PresetName { get; init; }

    /// <summary>One of the host's own drawings, by name, drawn in place of a preset.</summary>
    public string? BuiltIn { get; init; }

    /// <summary>How many bars a built-in bar style draws.</summary>
    public int BarCount { get; init; } = VisualisationEntry.DefaultBarCount;

    /// <summary>How a built-in drawing is colored.</summary>
    public VisualiserColorScheme ColorScheme { get; init; }

    /// <summary>The color for <see cref="VisualiserColorScheme.Single"/>, as <c>#rrggbb</c>.</summary>
    public string? Color { get; init; }

    /// <summary>Where an imported preset's file is fetched from.</summary>
    /// <remarks>Changes when the file is re-imported, so the same URL again keeps the picture
    /// running and a new one loads the new file.</remarks>
    public string? PresetUrl { get; init; }

    /// <summary>Percent of the preset's own brightness.</summary>
    public int Brightness { get; init; } = 100;

    /// <summary>Percent of the preset's own color.</summary>
    public int Saturation { get; init; } = 100;

    /// <summary>How hard the picture reacts to the music, in percent, whatever it is listening to.</summary>
    public int Sensitivity { get; init; } = 100;

    /// <summary>Where the song's levels, read by the host, are fetched from; null when the host has
    /// none for it.</summary>
    /// <remarks>For a song the screen cannot listen to itself — an encoded song where the web view
    /// has no <c>captureStream</c>. A fetch waits for the read, so the URL is sent at once.</remarks>
    public string? LevelsUrl { get; init; }

    /// <summary>A video the screen plays muted and looping in place of a preset, from its start each song.</summary>
    public string? VideoUrl { get; init; }

    /// <summary>The venue's main, light and dark colors, each <c>#rrggbb</c>, for a built-in that
    /// respects the venue's theme; it draws in these in place of <see cref="ColorScheme"/>. Null
    /// draws in <see cref="ColorScheme"/>.</summary>
    public IReadOnlyList<string>? VenuePalette { get; init; }

    /// <summary>True for the venue's look while nothing plays: drawn in place of the placeholder image,
    /// under the "Up next" card, hearing the break music where the page can tap it. A song loading
    /// takes it over or, once it plays, down. False for a song's.</summary>
    public bool Idle { get; init; }
}

/// <summary>The colors the venue gives everything the screen draws besides the marquee, sent
/// whole on connect and whenever the venue moves.</summary>
/// <remarks>Each is <c>#rrggbb</c>, or null for the screen's own. Lyric colors apply only where a
/// song's timing names none.</remarks>
public sealed class SetScreenThemeCommand : ScreenCommandBase
{
    /// <summary>Behind everything the screen draws.</summary>
    public string? Background { get; init; }

    /// <summary>Sung words.</summary>
    public string? LyricsSung { get; init; }

    /// <summary>Words not yet sung.</summary>
    public string? LyricsUnsung { get; init; }

    /// <summary>The edge round every word.</summary>
    public string? LyricsOutline { get; init; }

    /// <summary>The title card a song opens on.</summary>
    public string? IntroText { get; init; }

    /// <summary>The edge round the title card's words.</summary>
    public string? IntroOutline { get; init; }

    /// <summary>The "Up next" card's words.</summary>
    public string? NextSingerText { get; init; }

    /// <summary>The singer's name on the "Up next" card.</summary>
    public string? NextSingerName { get; init; }

    /// <summary>The panel behind the "Up next" card.</summary>
    public string? NextSingerPanel { get; init; }

    /// <summary>The line round the "Up next" card's panel.</summary>
    public string? NextSingerPanelEdgeColor { get; init; }

    /// <summary>The edge round each of the "Up next" card's words.</summary>
    public string? NextSingerWordEdgeColor { get; init; }

    /// <summary>How solid the "Up next" card's panel is, 0–100.</summary>
    public int NextSingerPanelOpacity { get; init; } = 62;

    /// <summary>off, light or strong: the blur behind the "Up next" card's panel.</summary>
    public string? NextSingerPanelBlur { get; init; }

    /// <summary>none, thin or thick: the line round the "Up next" card's panel.</summary>
    public string? NextSingerPanelEdge { get; init; }

    /// <summary>none, outline, shadow or glow: the edge round the "Up next" card's words.</summary>
    public string? NextSingerWordEdge { get; init; }

    /// <summary>Draws the card's label and song line unfaded.</summary>
    public bool NextSingerFullStrengthLines { get; init; }

    /// <summary>small, medium or large: the singer's name on the "Up next" card.</summary>
    public string? NextSingerNameSize { get; init; }

    /// <summary>The break music card's words.</summary>
    public string? BreakMusicCardText { get; init; }

    /// <summary>The panel behind the break music card.</summary>
    public string? BreakMusicCardBackground { get; init; }

    /// <summary>The frame round a QR code.</summary>
    public string? QrCodeFrame { get; init; }

    /// <summary>The words under a QR code.</summary>
    public string? QrCodeCaption { get; init; }
}

/// <summary>What the intro card says, as finished strings: the screen holds no library or queue.</summary>
public sealed class ScreenIntroCard
{
    /// <summary>The song's title.</summary>
    public required string Title { get; init; }

    /// <summary>Null where the song has no artist recorded.</summary>
    public string? Artist { get; init; }

    /// <summary>The name the room should hear, the alias where the venue allows one; null when
    /// there is nobody to name.</summary>
    public string? Singer { get; init; }
}

/// <summary>Base for state the LocalScreen app reports back to the host.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(ScreenPlaybackState), "playback")]
[JsonDerivedType(typeof(ScreenBackgroundState), "background")]
public abstract class ScreenStateBase : IScreenState { }

/// <summary>Sent when the background track ends; the song's position clock must not see this.</summary>
public sealed class ScreenBackgroundState : ScreenStateBase
{
    /// <summary>True exactly once per track, when it played out on its own.</summary>
    public required bool HasEnded { get; init; }
}

/// <summary>Where the current song is, reported back for the host's own position clock.</summary>
public sealed class ScreenPlaybackState : ScreenStateBase
{
    /// <summary>The stream the screen is playing, not a file; a screen opens nothing local.</summary>
    public required string? StreamUrl { get; init; }

    /// <summary>Whether the song is currently playing.</summary>
    public required bool IsPlaying { get; init; }

    /// <summary>How far into the song playback currently is.</summary>
    public required TimeSpan Position { get; init; }

    /// <summary>Sample time via the screen's measured offset. Null before one is established.</summary>
    public DateTime? SampledAtUtc { get; init; }

    /// <summary>True exactly once per song, when it played out to its end on the screen.</summary>
    /// <remarks>How a song that sits at its end still reporting playing gets concluded: the host's
    /// clock alone waits for a duration the stream may never quite reach.</remarks>
    public bool HasEnded { get; init; }

    /// <summary>Whether the screen is holding the song back before its start, so a singer is led in.
    /// <see cref="Position"/> is then the song's zero and does not move until the hold runs out.</summary>
    public bool IsHolding { get; init; }
}

/// <summary>Where every component goes, how big, and at which moments: two rows, each ordered left
/// to right. Sent whole on connect and on every venue change (a draft being edited included). The
/// screen decides the moment from its own clock and shows each component only then.</summary>
public sealed class SetScreenLayoutCommand : ScreenCommandBase
{
    /// <summary>One entry per component, every component listed; one that is off has
    /// <see cref="ScreenSlot.Off"/>.</summary>
    public IReadOnlyList<ScreenLayoutPlacement> Items { get; init; } = [];

    /// <summary>How many of the top row's components sit before its gap.</summary>
    public int TopGap { get; init; }

    /// <summary>How many of the bottom row's components sit before its gap.</summary>
    public int BottomGap { get; init; }

    /// <summary>How far the top row sits in from the screen's top edge, as a percent of its shorter
    /// side. The row moves whole: its bands as well as its badges.</summary>
    public double MarginTop { get; init; }

    /// <summary>How far the bottom row sits in from the bottom edge; as <see cref="MarginTop"/>.</summary>
    public double MarginBottom { get; init; }

    /// <summary>How far both rows sit in from the left edge; as <see cref="MarginTop"/>.</summary>
    public double MarginLeft { get; init; }

    /// <summary>How far both rows sit in from the right edge; as <see cref="MarginTop"/>.</summary>
    public double MarginRight { get; init; }

    /// <summary>A layout being edited, not yet saved: the screen shows every placed component
    /// whatever the moment, with a labeled stand-in for one that has nothing to show right now, so
    /// the host sees where everything goes on an idle screen.</summary>
    public bool Draft { get; init; }
}

/// <summary>One component's place, as <see cref="SetScreenLayoutCommand"/> carries it.</summary>
public sealed class ScreenLayoutPlacement
{
    /// <summary>The component.</summary>
    public required ScreenItem Item { get; init; }

    /// <summary>Its row.</summary>
    public ScreenSlot Slot { get; init; }

    /// <summary>Its place in its row, left to right, from 0.</summary>
    public int Order { get; init; }

    /// <summary>How big.</summary>
    public ScreenItemSize Size { get; init; }

    /// <summary>When it shows.</summary>
    public ScreenMoments Moments { get; init; }
}

/// <summary>What one component shows now; sent whole whenever it changes. Null content means it has
/// nothing to show, so it takes no room.</summary>
/// <remarks>Where it goes is <see cref="SetScreenLayoutCommand"/>'s; this is only what it says. The
/// lyric bar is the exception: it is worked out from a song's words and rides
/// <see cref="SetTimedLyricsCommand.Progress"/>, so one song's bars can never sit over another's
/// words.</remarks>
public sealed class SetScreenComponentCommand : ScreenCommandBase
{
    /// <summary>The component.</summary>
    public required ScreenItem Item { get; init; }

    /// <summary>What it shows, or null for nothing.</summary>
    public ScreenComponentContent? Content { get; init; }
}

/// <summary>What the screen needs to tell the moments of the night apart, besides its own clock:
/// whether someone is singing.</summary>
public sealed class SetScreenStateCommand : ScreenCommandBase
{
    /// <summary>A singer's turn is loaded, playing or paused. An ad is not a performance.</summary>
    public bool PerformanceUnderWay { get; init; }
}

/// <summary>Whether the screen may listen to this computer's own sound (App Settings) for the idle
/// visualization and the "Up next" card's, so break music playing in another app moves it.</summary>
/// <remarks>Only a Windows screen can; elsewhere it is read and nothing is captured.</remarks>
public sealed class SetSystemAudioCommand : ScreenCommandBase
{
    public bool Allowed { get; init; }
}

/// <summary>What a component shows; one type per component, so each is drawn from its own fields.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(MarqueeContent), "marquee")]
[JsonDerivedType(typeof(QrCodeContent), "qrCode")]
[JsonDerivedType(typeof(BreakMusicCardContent), "breakMusicCard")]
[JsonDerivedType(typeof(SongTitleContent), "songTitle")]
[JsonDerivedType(typeof(SingerNameContent), "singerName")]
[JsonDerivedType(typeof(UpNextContent), "upNext")]
[JsonDerivedType(typeof(VenueLogoContent), "venueLogo")]
[JsonDerivedType(typeof(HostLogoContent), "hostLogo")]
public abstract class ScreenComponentContent { }

/// <summary>The marquee band. Singers arrive as names; a screen has no library to resolve ids.</summary>
public sealed class MarqueeContent : ScreenComponentContent
{
    /// <summary>Every upcoming turn's segments run together in queue order, a
    /// <see cref="MarqueeSegmentKind.Separator"/> between two turns; composed host-side so the
    /// screen never parses <see cref="Venue.VenueSettings.MarqueeEntryFormat"/> itself.</summary>
    public IReadOnlyList<MarqueeSegment> Entries { get; init; } = [];

    /// <summary>The venue's own line, e.g. a drink special. Null shows only singers.</summary>
    public string? Message { get; init; }

    /// <summary>Null leaves the screen's own default; sent as CSS colors for the screen to draw with.</summary>
    public string? BackgroundColor { get; init; }

    /// <summary>Null leaves the screen's own default; sent as CSS colors for the screen to draw with.</summary>
    public string? TextColor { get; init; }

    /// <summary>Colors a <see cref="MarqueeSegmentKind.Singer"/> run; null takes <see cref="TextColor"/>.</summary>
    public string? SingerColor { get; init; }

    /// <summary>Colors a <see cref="MarqueeSegmentKind.Song"/> run; null takes <see cref="TextColor"/>.</summary>
    public string? SongColor { get; init; }

    /// <summary>Colors the divider glyph; null leaves the screen's own dimmed default.</summary>
    public string? DividerColor { get; init; }

    /// <summary>The divider glyph resolved host-side from the venue's chosen shape; null or empty
    /// draws no divider at all (shape "None"), for a <see cref="MarqueeSegmentKind.Separator"/> and
    /// for the divider the screen draws of its own accord before <see cref="Message"/>.</summary>
    public string? DividerGlyph { get; init; }

    /// <summary>Percent of the band that is color rather than picture; null leaves the screen's
    /// own default.</summary>
    public int? BackgroundOpacityPercent { get; init; }

    /// <summary>Text height in pixels; zero leaves the screen's own size.</summary>
    public int FontSizePixels { get; init; }

    /// <summary>Pixels a second; zero leaves the screen's own speed.</summary>
    public int ScrollSpeed { get; init; }

    /// <summary>Holds the "Up next" label at the leading edge instead of scrolling it past.</summary>
    public bool PinLabel { get; init; }

    /// <summary>One copy crosses the whole band before the next pass, instead of copies following
    /// each other to fill it.</summary>
    public bool OncePerPass { get; init; }
}

/// <summary>The guest QR code, with the venue's defaults resolved; the screen decides nothing itself.</summary>
public sealed class QrCodeContent : ScreenComponentContent
{
    /// <summary>The finished picture, an SVG data URI; the screen holds no QR library.</summary>
    public required string ImageUrl { get; init; }

    /// <summary>Text shown beside the code. Null shows the code alone.</summary>
    public string? Caption { get; init; }

    /// <summary>Modules across; the picture carries no quiet zone (see <see cref="SafeZone"/>).</summary>
    public int Modules { get; init; }

    /// <summary>White margin around the code, in modules, resolved from the venue; never zero.</summary>
    public int SafeZone { get; init; }
}

/// <summary>What the break music is playing, already composed. Sent only while it plays.</summary>
public sealed class BreakMusicCardContent : ScreenComponentContent
{
    /// <summary>The track's title.</summary>
    public required string Title { get; init; }

    /// <summary>Null where the provider could not say.</summary>
    public string? Artist { get; init; }
}

/// <summary>The song being sung.</summary>
public sealed class SongTitleContent : ScreenComponentContent
{
    /// <summary>The song's title.</summary>
    public required string Title { get; init; }

    /// <summary>Null where the song has no artist recorded.</summary>
    public string? Artist { get; init; }
}

/// <summary>Who is on the mic, as the room should see them (the alias where the venue allows one).</summary>
public sealed class SingerNameContent : ScreenComponentContent
{
    /// <summary>The name.</summary>
    public required string Name { get; init; }
}

/// <summary>The next singer, as the marquee names them.</summary>
public sealed class UpNextContent : ScreenComponentContent
{
    /// <summary>The next singer's name.</summary>
    public required string Singer { get; init; }

    /// <summary>Their next song's title; null with nothing queued.</summary>
    public string? Song { get; init; }
}

/// <summary>The venue's logo.</summary>
public sealed class VenueLogoContent : ScreenComponentContent
{
    /// <summary>Where the screen loads the picture from.</summary>
    public required string ImageUrl { get; init; }
}

/// <summary>The host's (the KJ company's) logo.</summary>
public sealed class HostLogoContent : ScreenComponentContent
{
    /// <summary>Where the screen loads the picture from.</summary>
    public required string ImageUrl { get; init; }
}
